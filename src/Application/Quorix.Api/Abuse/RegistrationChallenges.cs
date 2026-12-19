// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Hosting;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Abuse;

/// <summary>An issued proof-of-work challenge.</summary>
public sealed record IssuedChallenge(string Challenge, int Difficulty, DateTimeOffset ExpiresAt);

/// <summary>
/// Stateless proof-of-work for registration. A challenge is <c>v1.{payload}.{mac}</c> (base64url):
/// payload = 16 random bytes, difficulty and expiry; mac = HMAC-SHA256 under a server key, so the server
/// stores nothing until a challenge is redeemed. The agent finds a solution (at most 64 printable ASCII
/// characters) such that SHA-256(<c>challenge + ":" + solution</c>) starts with <c>difficulty</c> zero bits,
/// about 2^difficulty hashes. A redeemed challenge is remembered until it expires, so it works once.
/// </summary>
public sealed class RegistrationChallenges
{
    public const int MaxSolutionLength = 64;

    private const string Version = "v1";
    private const int NonceBytes = 16;

    private readonly byte[]? _key;
    private readonly RegistrationChallengeOptions _options;
    private readonly IUseOnceStore _useOnce;
    private readonly TimeProvider _timeProvider;

    public RegistrationChallenges(IOptions<AbuseOptions> options, IHostEnvironment environment, IUseOnceStore useOnce, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        _options = options.Value.Registration;
        _useOnce = useOnce;
        _timeProvider = timeProvider;
        if (_options.Difficulty is < 1 or > 32)
        {
            throw new InvalidOperationException("Abuse:Registration:Difficulty must be from 1 to 32.");
        }

        byte[]? key = null;
        if (!string.IsNullOrWhiteSpace(_options.ChallengeKey))
        {
            key = Convert.FromBase64String(_options.ChallengeKey);
            if (key.Length < 32)
            {
                throw new InvalidOperationException("Abuse:Registration:ChallengeKey must be at least 32 bytes (base64).");
            }
        }
        else if (environment.IsDevelopment())
        {
            key = RandomNumberGenerator.GetBytes(32);
        }

        _key = key;
    }

    public IssuedChallenge Issue()
    {
        DateTimeOffset expiresAt = _timeProvider.GetUtcNow() + _options.Lifetime;
        byte[] payload = new byte[NonceBytes + 1 + 8];
        RandomNumberGenerator.Fill(payload.AsSpan(0, NonceBytes));
        payload[NonceBytes] = (byte)_options.Difficulty;
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(NonceBytes + 1), expiresAt.ToUnixTimeSeconds());
        string encoded = Base64Url.EncodeToString(payload);
        return new IssuedChallenge($"{Version}.{encoded}.{Base64Url.EncodeToString(Mac(Version + "." + encoded))}", _options.Difficulty, DateTimeOffset.FromUnixTimeSeconds(expiresAt.ToUnixTimeSeconds()));
    }

    /// <summary>Null when the solution is valid and the challenge was unused; otherwise a fixed sentence.</summary>
    public async Task<string?> RedeemAsync(string? challenge, string? solution, CancellationToken cancellationToken)
    {
        if (challenge is null || challenge.Length > 128 || challenge.Split('.') is not [Version, string encoded, string mac])
        {
            return "Send the challenge from GET /v1/agents/register/challenge exactly as given.";
        }

        byte[] payload;
        try
        {
            payload = Base64Url.DecodeFromChars(encoded);
            if (payload.Length != NonceBytes + 1 + 8 || !CryptographicOperations.FixedTimeEquals(Base64Url.DecodeFromChars(mac), Mac(Version + "." + encoded)))
            {
                return "The challenge was not issued by this server.";
            }
        }
        catch (FormatException)
        {
            return "The challenge was not issued by this server.";
        }

        DateTimeOffset expiresAt = DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(NonceBytes + 1)));
        if (expiresAt <= _timeProvider.GetUtcNow())
        {
            return "The challenge has expired; request a new one.";
        }

        if (solution is null || solution.Length is 0 or > MaxSolutionLength || !solution.All(c => c is > ' ' and <= '~'))
        {
            return $"Send a solution of 1-{MaxSolutionLength} printable ASCII characters.";
        }

        if (LeadingZeroBits(SHA256.HashData(Encoding.ASCII.GetBytes(challenge + ":" + solution))) < payload[NonceBytes])
        {
            return "The solution does not meet the challenge's difficulty.";
        }

        UseOnceKey marker = new(UseOnceKind.RegistrationChallenge, null, ContentHash.Of(Encoding.ASCII.GetBytes(challenge)));
        if (!await _useOnce.TryUseAsync(marker, expiresAt, cancellationToken))
        {
            return "This challenge was already used; request a new one.";
        }

        await _useOnce.PurgeExpiredAsync(marker, _timeProvider.GetUtcNow(), cancellationToken);
        return null;
    }

    public static int LeadingZeroBits(ReadOnlySpan<byte> hash)
    {
        int bits = 0;
        foreach (byte b in hash)
        {
            if (b == 0)
            {
                bits += 8;
                continue;
            }

            return bits + BitOperations.LeadingZeroCount((uint)b) - 24;
        }

        return bits;
    }

    private byte[] Mac(string text) =>
        HMACSHA256.HashData(_key ?? throw new ServiceNotConfiguredException("Abuse:Registration:ChallengeKey is not configured."), Encoding.ASCII.GetBytes(text));
}
