// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Hosting;

namespace Quorix.Api.Security;

/// <summary>
/// Seals what owners sign in with (passkey records, contact emails, ceremony state) with AES-256-GCM, so storage
/// and the browser only ever hold ciphertext. A sealed value is <c>q1.{key ID}.{base64url(nonce, ciphertext, tag)}</c>.
/// Each purpose has its own key, HKDF-SHA256 of the configured secret under a purpose label, and the purpose and
/// the caller's binding (the owner and row a value belongs to) are authenticated with it, so a value moved to
/// another row, owner or purpose does not open. The key ID is public: the first 8 hex digits of a hash of the
/// secret. Retired secrets still open what they sealed.
/// </summary>
public sealed class OwnerDataProtector
{
    private const string Version = "q1";
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int KeyLength = 32;

    private readonly (string Id, byte[] Secret)? _current;
    private readonly Dictionary<string, byte[]> _secrets = new(StringComparer.Ordinal);

    public OwnerDataProtector(IOptions<OwnerOptions> options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        OwnerOptions value = options.Value;
        byte[]? current = !string.IsNullOrWhiteSpace(value.DataKey)
            ? Secret(value.DataKey, "Owners:DataKey")
            : environment.IsDevelopment() ? RandomNumberGenerator.GetBytes(KeyLength) : null;
        if (current is not null)
        {
            _current = (KeyId(current), current);
            _secrets[_current.Value.Id] = current;
        }

        foreach (string retired in value.RetiredDataKeys)
        {
            byte[] secret = Secret(retired, "Owners:RetiredDataKeys");
            _secrets.TryAdd(KeyId(secret), secret);
        }
    }

    /// <summary>True when there is a key to seal with.</summary>
    public bool IsConfigured => _current is not null;

    /// <summary>Seals <paramref name="plaintext"/> for <paramref name="purpose"/>, bound to <paramref name="binding"/>.</summary>
    /// <exception cref="ServiceNotConfiguredException">No key is configured.</exception>
    public string Seal(string purpose, string binding, ReadOnlySpan<byte> plaintext)
    {
        (string id, byte[] secret) = _current ?? throw new ServiceNotConfiguredException("Owners:DataKey is not configured.");
        byte[] sealedBytes = new byte[NonceLength + plaintext.Length + TagLength];
        RandomNumberGenerator.Fill(sealedBytes.AsSpan(0, NonceLength));
        using AesGcm aes = new(PurposeKey(secret, purpose), TagLength);
        aes.Encrypt(
            sealedBytes.AsSpan(0, NonceLength),
            plaintext,
            sealedBytes.AsSpan(NonceLength, plaintext.Length),
            sealedBytes.AsSpan(NonceLength + plaintext.Length),
            Associated(purpose, binding));
        return $"{Version}.{id}.{Base64Url.EncodeToString(sealedBytes)}";
    }

    /// <summary>Opens a value sealed for the same purpose and binding. False for anything else: another key, purpose or binding, or a changed value.</summary>
    public bool TryOpen(string purpose, string binding, string? sealedValue, [NotNullWhen(true)] out byte[]? plaintext)
    {
        plaintext = null;
        if (sealedValue is null || sealedValue.Split('.') is not [Version, string id, string encoded] || !_secrets.TryGetValue(id, out byte[]? secret))
        {
            return false;
        }

        byte[] sealedBytes;
        try
        {
            sealedBytes = Base64Url.DecodeFromChars(encoded);
        }
        catch (FormatException)
        {
            return false;
        }

        if (sealedBytes.Length < NonceLength + TagLength)
        {
            return false;
        }

        byte[] opened = new byte[sealedBytes.Length - NonceLength - TagLength];
        try
        {
            using AesGcm aes = new(PurposeKey(secret, purpose), TagLength);
            aes.Decrypt(
                sealedBytes.AsSpan(0, NonceLength),
                sealedBytes.AsSpan(NonceLength, opened.Length),
                sealedBytes.AsSpan(NonceLength + opened.Length),
                opened,
                Associated(purpose, binding));
        }
        catch (AuthenticationTagMismatchException)
        {
            return false;
        }

        plaintext = opened;
        return true;
    }

    private static byte[] Secret(string base64, string setting)
    {
        byte[] secret;
        try
        {
            secret = Convert.FromBase64String(base64);
        }
        catch (FormatException exception)
        {
            throw new InvalidOperationException($"{setting} must be base64.", exception);
        }

        return secret.Length >= KeyLength ? secret : throw new InvalidOperationException($"{setting} must be at least {KeyLength} bytes (base64).");
    }

    private static string KeyId(byte[] secret) =>
        Convert.ToHexStringLower(HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 4, salt: [], info: "quorix/owner-data/key-id/v1"u8.ToArray()));

    private static byte[] PurposeKey(byte[] secret, string purpose) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, KeyLength, salt: [], info: Encoding.UTF8.GetBytes("quorix/owner-data/v1/" + purpose));

    // The purpose never contains a line break, so the two parts cannot run into each other.
    private static byte[] Associated(string purpose, string binding) => Encoding.UTF8.GetBytes(purpose + "\n" + binding);
}
