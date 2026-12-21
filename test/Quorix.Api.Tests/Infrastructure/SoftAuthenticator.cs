// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>
/// A software WebAuthn authenticator holding one ES256 passkey: it answers creation options with a
/// <c>none</c>-format attestation and request options with a signed assertion, as a browser would send them.
/// The settable members let a test misbehave (another origin, no user verification, a counter that goes back).
/// </summary>
public sealed class SoftAuthenticator : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public byte[] CredentialId { get; } = RandomNumberGenerator.GetBytes(32);

    public string Origin { get; set; } = ApiFactory.WebOrigin;

    /// <summary>The relying party ID to hash into the authenticator data; null uses the one in the options.</summary>
    public string? RelyingPartyId { get; set; }

    public bool UserVerified { get; set; } = true;

    public bool CrossOrigin { get; set; }

    public uint Counter { get; set; }

    /// <summary>The user handle stored at creation: the owner's ID.</summary>
    public string? UserHandle { get; set; }

    public void Dispose() => _key.Dispose();

    /// <summary>The <c>PublicKeyCredential</c> JSON answering <c>navigator.credentials.create</c>.</summary>
    public JsonNode Create(JsonNode options)
    {
        UserHandle = Encoding.UTF8.GetString(Base64Url.DecodeFromChars((string)options["user"]!["id"]!));
        byte[] authData = AuthenticatorData(RelyingPartyId ?? (string)options["rp"]!["id"]!, attested: true);
        using MemoryStream attestation = new();
        attestation.Write([0xA3, 0x63]);
        attestation.Write("fmt"u8);
        attestation.Write([0x64]);
        attestation.Write("none"u8);
        attestation.Write([0x67]);
        attestation.Write("attStmt"u8);
        attestation.Write([0xA0, 0x68]);
        attestation.Write("authData"u8);
        attestation.Write([0x58, (byte)authData.Length]);
        attestation.Write(authData);
        return Credential(new JsonObject
        {
            ["clientDataJSON"] = Text(ClientData("webauthn.create", (string)options["challenge"]!)),
            ["attestationObject"] = Text(attestation.ToArray()),
            ["transports"] = new JsonArray("internal"),
        });
    }

    /// <summary>The <c>PublicKeyCredential</c> JSON answering <c>navigator.credentials.get</c>.</summary>
    public JsonNode Get(JsonNode options)
    {
        byte[] clientData = ClientData("webauthn.get", (string)options["challenge"]!);
        byte[] authData = AuthenticatorData(RelyingPartyId ?? (string)options["rpId"]!, attested: false);
        byte[] signature = _key.SignData([.. authData, .. SHA256.HashData(clientData)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return Credential(new JsonObject
        {
            ["clientDataJSON"] = Text(clientData),
            ["authenticatorData"] = Text(authData),
            ["signature"] = Text(signature),
            ["userHandle"] = Text(Encoding.UTF8.GetBytes(UserHandle ?? string.Empty)),
        });
    }

    private static string Text(byte[] bytes) => Base64Url.EncodeToString(bytes);

    private JsonObject Credential(JsonObject response) => new()
    {
        ["id"] = Text(CredentialId),
        ["rawId"] = Text(CredentialId),
        ["type"] = "public-key",
        ["response"] = response,
        ["clientExtensionResults"] = new JsonObject(),
        ["authenticatorAttachment"] = "platform",
    };

    private byte[] ClientData(string type, string challenge) =>
        JsonSerializer.SerializeToUtf8Bytes(new { type, challenge, origin = Origin, crossOrigin = CrossOrigin });

    private byte[] AuthenticatorData(string relyingPartyId, bool attested)
    {
        using MemoryStream data = new();
        data.Write(SHA256.HashData(Encoding.UTF8.GetBytes(relyingPartyId)));
        data.WriteByte((byte)(0x01 | (UserVerified ? 0x04 : 0) | (attested ? 0x40 : 0)));
        data.Write([(byte)(Counter >> 24), (byte)(Counter >> 16), (byte)(Counter >> 8), (byte)Counter]);
        if (attested)
        {
            ECParameters parameters = _key.ExportParameters(includePrivateParameters: false);
            data.Write(new byte[16]);
            data.Write([0, (byte)CredentialId.Length]);
            data.Write(CredentialId);
            data.Write([0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20]);
            data.Write(parameters.Q.X!);
            data.Write([0x22, 0x58, 0x20]);
            data.Write(parameters.Q.Y!);
        }

        return data.ToArray();
    }
}
