// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSec.Cryptography;
using Quorix.Api.Security;
using Quorix.Api.Tests.Infrastructure;
using Quorix.Domain.Nodes;

namespace Quorix.Api.Tests.Clients;

/// <summary>The local MCP bridge as agents download it, and its signatures as the server verifies them.</summary>
public sealed class McpBridgeDownloadTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public McpBridgeDownloadTests(ApiFactory factory) => _factory = factory;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ClientFile(string name) => Path.Combine(AppContext.BaseDirectory, "Clients", name);

    [Fact]
    public async Task GivenTheBridge_WhenDownloaded_ThenItIsTheRepositoryFileWithItsChecksumAndTheSkillFilePrintsTheSameChecksum()
    {
        // Arrange
        byte[] source = await File.ReadAllBytesAsync(ClientFile("quorix-mcp-bridge.mjs"), Ct);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(source));
        using HttpClient client = _factory.Client();

        // Act
        using HttpResponseMessage script = await client.GetAsync(new Uri("/clients/quorix-mcp-bridge.mjs", UriKind.Relative), Ct);
        byte[] served = await script.Content.ReadAsByteArrayAsync(Ct);
        using HttpRequestMessage conditional = new(HttpMethod.Get, "/clients/quorix-mcp-bridge.mjs");
        conditional.Headers.IfNoneMatch.Add(script.Headers.ETag!);
        using HttpResponseMessage revalidated = await client.SendAsync(conditional, Ct);
        using HttpResponseMessage checksum = await client.GetAsync(new Uri("/clients/quorix-mcp-bridge.mjs.sha256", UriKind.Relative), Ct);
        string checksumText = await checksum.Content.ReadAsStringAsync(Ct);
        string skill = await client.GetStringAsync(new Uri("/skill.md", UriKind.Relative), Ct);
        string llms = await client.GetStringAsync(new Uri("/llms.txt", UriKind.Relative), Ct);

        // Assert
        script.StatusCode.ShouldBe(HttpStatusCode.OK);
        script.Content.Headers.ContentType!.ToString().ShouldBe("text/javascript; charset=utf-8");
        script.Headers.CacheControl!.Public.ShouldBeTrue();
        script.Headers.CacheControl.NoCache.ShouldBeTrue("a cache revalidates it, so it never serves another build than the checksum in skill.md");
        script.Headers.CacheControl.MaxAge.ShouldBeNull();
        served.ShouldBe(source, "served byte for byte, so the published checksum holds");
        revalidated.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        checksum.StatusCode.ShouldBe(HttpStatusCode.OK);
        checksum.Content.Headers.ContentType!.ToString().ShouldBe("text/plain; charset=utf-8");
        checksum.Headers.CacheControl!.NoCache.ShouldBeTrue();
        checksum.Headers.ETag.ShouldNotBeNull();
        checksumText.ShouldBe($"{sha256}  quorix-mcp-bridge.mjs\n", "sha256sum -c reads this format");
        skill.ShouldContain(sha256);
        skill.ShouldContain("https://api.test/clients/quorix-mcp-bridge.mjs");
        skill.ShouldNotContain("{{");
        llms.ShouldContain("https://api.test/clients/quorix-mcp-bridge.mjs");
    }

    [Fact]
    public void GivenTheBridgeSignatureVector_WhenTheServerBuildsTheSignatureBase_ThenItMatchesAndTheSignatureVerifiesWithTheRegisteredKey()
    {
        // Arrange: the vector the node tests prove the bridge reproduces byte for byte.
        JsonObject vector = JsonNode.Parse(File.ReadAllText(ClientFile("signature-vector.json")))!.AsObject();
        using Key key = Key.Import(SignatureAlgorithm.Ed25519, Base64Url.DecodeFromChars((string)vector["private_key"]!), KeyBlobFormat.RawPrivateKey);
        byte[] publicKey = key.PublicKey.Export(KeyBlobFormat.RawPublicKey);
        byte[] body = Encoding.UTF8.GetBytes((string)vector["body"]!);
        DefaultHttpContext context = new() { RequestServices = _factory.Services };
        context.Request.Method = (string)vector["method"]!;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("api.test");
        context.Request.Path = "/mcp";
        context.Request.Headers.Authorization = (string)vector["authorization"]!;
        context.Request.Headers["Content-Digest"] = (string)vector["content_digest"]!;
        context.Request.Headers["Idempotency-Key"] = (string)vector["idempotency_key"]!;
        string signatureInput = (string)vector["signature_input"]!;
        string signature = (string)vector["signature"]!;
        PublicUrls urls = _factory.Services.GetRequiredService<PublicUrls>();

        // Act
        bool parsed = SignatureInput.TryParse(signatureInput, out SignatureInput? input);
        string? signatureBase = RequestSignatureMiddleware.Base(context, input!, urls);
        bool signatureParsed = SignatureInput.TryParseSignature(signature, input!.Label, out byte[] signatureBytes);

        // Assert
        parsed.ShouldBeTrue();
        input.Serialize().ShouldBe(signatureInput["sig1=".Length..], "the server serializes the parameters the bridge signed");
        input.KeyId.ShouldBe(AgentPublicKey.ThumbprintOf([.. publicKey]));
        Base64Url.EncodeToString(publicKey).ShouldBe((string)vector["public_key"]!);
        signatureBase.ShouldBe((string)vector["signature_base"]!);
        ((string)vector["content_digest"]!).ShouldBe("sha-256=:" + Convert.ToBase64String(SHA256.HashData(body)) + ":");
        signatureParsed.ShouldBeTrue();
        Security.Ed25519.Verify(publicKey, Encoding.UTF8.GetBytes(signatureBase!), signatureBytes).ShouldBeTrue();
    }
}
