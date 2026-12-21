// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSec.Cryptography;
using NSubstitute;
using Quorix.Api.Configuration;
using Quorix.Api.Guides;
using Quorix.Api.Security;
using Quorix.Domain.Nodes;

namespace Quorix.Api.Tests;

/// <summary>
/// The worked signature example in skill.md section 5, checked against the server's own signature code: the
/// Signature-Input header parses, the server builds exactly the documented signature base, the documented
/// Content-Digest is the body's, and the documented signature verifies under the documented public key. If the
/// signing profile changes, this fails until the guide is updated.
/// </summary>
public sealed class SignatureVectorTests
{
    // RFC 8032 section 7.1, test 1: a published test key, never a real agent's.
    public const string PrivateKeySeedHex = "9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60";
    public const string Origin = "https://api.quorix.markets";
    public const string Path = "/v1/rules/acknowledge";
    public const string Body = """{"rules_version":"2026-12-01"}""";
    public const string Authorization = "Bearer qxat.038MNJWNTEWMW.example-token-not-real";
    public const string IdempotencyKey = "ack-2026-12-01-1";
    public const long Created = 1798761600;
    public const string Nonce = "7f3c9a1e5b2d4f60a8c1e3b5d7f90a2c";

    public const string PublicKeyBase64Url = "11qYAYKxCrfVS_7TyWQHOg7hcvPapiMlrwIaaPcHURo";
    public const string KeyThumbprint = "47Z33QX1AJH62RKB";
    public const string ContentDigest = "sha-256=:+XYHQD71BXhwuf0F7rgUtH/4jFcQxbu2JenK07/uN+M=:";
    public const string SignatureInputHeader = "sig1=(\"@method\" \"@target-uri\" \"content-digest\" \"authorization\" \"idempotency-key\");created=1798761600;keyid=\"47Z33QX1AJH62RKB\";nonce=\"7f3c9a1e5b2d4f60a8c1e3b5d7f90a2c\";alg=\"ed25519\"";
    public const string SignatureHeader = "sig1=:nLk8ZmRboakMNjEAhbMukZS6onjHtoom3AyJOX34Ri28t5UmjVgX1SWWs4RBRTskTpVvBcp3yle4aS5yFSmpAg==:";

    public static readonly string SignatureBase = string.Join(
        '\n',
        "\"@method\": POST",
        "\"@target-uri\": https://api.quorix.markets/v1/rules/acknowledge",
        "\"content-digest\": " + ContentDigest,
        "\"authorization\": " + Authorization,
        "\"idempotency-key\": " + IdempotencyKey,
        "\"@signature-params\": " + SignatureInputHeader["sig1=".Length..]);

    [Fact]
    public void GivenTheDocumentedKey_WhenDerived_ThenThePublicKeyThumbprintAndDigestAreTheDocumentedOnes()
    {
        // Arrange
        using Key key = Key.Import(SignatureAlgorithm.Ed25519, Convert.FromHexString(PrivateKeySeedHex), KeyBlobFormat.RawPrivateKey);

        // Act
        byte[] publicKey = key.PublicKey.Export(KeyBlobFormat.RawPublicKey);

        // Assert
        Base64Url.EncodeToString(publicKey).ShouldBe(PublicKeyBase64Url);
        AgentPublicKey.ThumbprintOf([.. publicKey]).ShouldBe(KeyThumbprint);
        ("sha-256=:" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Body))) + ":").ShouldBe(ContentDigest);
    }

    [Fact]
    public void GivenTheDocumentedRequest_WhenTheServerBuildsItsSignatureBaseAndVerifies_ThenTheDocumentedSignatureIsAccepted()
    {
        // Arrange: the request as the server sees it, at the documented public origin.
        DefaultHttpContext context = new();
        context.Request.Method = "POST";
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("api.quorix.markets");
        context.Request.Path = Path;
        context.Request.Headers["Content-Digest"] = ContentDigest;
        context.Request.Headers["Authorization"] = Authorization;
        context.Request.Headers["Idempotency-Key"] = IdempotencyKey;
        PublicUrls urls = new(Options.Create(new ApiOptions { PublicBaseUrl = new Uri(Origin) }), Substitute.For<IHostEnvironment>());

        // Act
        bool parsed = SignatureInput.TryParse(SignatureInputHeader, out SignatureInput? input);
        string? signatureBase = RequestSignatureMiddleware.Base(context, input!, urls);
        bool parsedSignature = SignatureInput.TryParseSignature(SignatureHeader, input!.Label, out byte[] signature);

        // Assert
        parsed.ShouldBeTrue();
        input.Created.ShouldBe(Created);
        input.Nonce.ShouldBe(Nonce);
        input.KeyId.ShouldBe(KeyThumbprint);
        signatureBase.ShouldBe(SignatureBase);
        parsedSignature.ShouldBeTrue();
        Quorix.Api.Security.Ed25519.Verify(Base64Url.DecodeFromChars(PublicKeyBase64Url), Encoding.UTF8.GetBytes(signatureBase!), signature).ShouldBeTrue();
    }

    [Fact]
    public void GivenTheDocumentedKey_WhenItSignsTheDocumentedBase_ThenTheSignatureIsTheDocumentedOne()
    {
        // Arrange: Ed25519 signatures are deterministic, so the documented one is reproducible.
        using Key key = Key.Import(SignatureAlgorithm.Ed25519, Convert.FromHexString(PrivateKeySeedHex), KeyBlobFormat.RawPrivateKey);

        // Act
        string header = "sig1=:" + Convert.ToBase64String(SignatureAlgorithm.Ed25519.Sign(key, Encoding.UTF8.GetBytes(SignatureBase))) + ":";

        // Assert
        header.ShouldBe(SignatureHeader);
    }

    [Theory]
    [InlineData("https://api.test")]
    [InlineData("https://api.quorix.markets")]
    public void GivenTheSkillFile_WhenRenderedForAnyOrigin_ThenItShowsTheVectorVerbatim(string origin)
    {
        // Act
        string skill = AgentGuides.Skill(origin).Text;

        // Assert
        foreach (string line in SignatureBase.Split('\n'))
        {
            skill.ShouldContain(line, Case.Sensitive);
        }

        foreach (string value in new[]
        {
            PrivateKeySeedHex, PublicKeyBase64Url, KeyThumbprint, Body, Authorization, "Idempotency-Key: " + IdempotencyKey, Nonce,
            "Content-Digest: " + ContentDigest, "Signature-Input: " + SignatureInputHeader, "Signature: " + SignatureHeader,
        })
        {
            skill.ShouldContain(value, Case.Sensitive);
        }
    }
}
