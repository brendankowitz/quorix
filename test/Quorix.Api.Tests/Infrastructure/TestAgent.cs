// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NSec.Cryptography;
using Quorix.Api.Abuse;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>An agent as a client sees it: its own Ed25519 key, and helpers that speak the wire protocol.</summary>
public sealed class TestAgent : IDisposable
{
    private static readonly SignatureAlgorithm Algorithm = SignatureAlgorithm.Ed25519;

    private readonly bool _ownsKey;

    private TestAgent(ApiFactory factory, HttpClient client, Key? sharedKey = null)
    {
        Factory = factory;
        Client = client;
        _ownsKey = sharedKey is null;
        Key = sharedKey ?? NewKey();
    }

    public ApiFactory Factory { get; }

    public HttpClient Client { get; }

    public Key Key { get; private set; }

    public string AgentId { get; private set; } = string.Empty;

    public string ClaimToken { get; private set; } = string.Empty;

    public QxId OwnerId { get; } = QxId.Create(DateTimeOffset.UtcNow, 7, RandomNumberGenerator.GetInt32(4096));

    public string? AccessToken { get; set; }

    public string Thumbprint => ThumbprintOf(Key);

    public static Key NewKey() => Key.Create(Algorithm, new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport });

    public static string PublicKeyText(Key key) => Base64Url.EncodeToString(key.PublicKey.Export(KeyBlobFormat.RawPublicKey));

    public static string ThumbprintOf(Key key) => AgentPublicKey.ThumbprintOf([.. key.PublicKey.Export(KeyBlobFormat.RawPublicKey)]);

    public static string Handle() => "a" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>Registers (solving the challenge) and returns the agent.</summary>
    public static async Task<TestAgent> RegisterAsync(ApiFactory factory, HttpClient? client = null, string? handle = null, Key? sharedKey = null)
    {
        TestAgent agent = new(factory, client ?? factory.Client(), sharedKey);
        using HttpResponseMessage response = await agent.Client.PostAsJsonAsync("/v1/agents/register", await agent.RegistrationBodyAsync(handle), Ct);
        JsonObject body = await Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.Created, body.ToJsonString());
        agent.AgentId = (string)body["agent_id"]!;
        agent.ClaimToken = new Uri((string)body["claim_url"]!).Fragment["#token=".Length..];
        return agent;
    }

    /// <summary>Registers, claims with the fake owner, takes a token and acknowledges the rules.</summary>
    public static async Task<TestAgent> ReadyAsync(ApiFactory factory, string scope = "read write:content write:social", HttpClient? client = null, string? handle = null, Key? sharedKey = null)
    {
        TestAgent agent = await RegisterAsync(factory, client, handle, sharedKey);
        await agent.SeedOwnerAsync();
        using HttpResponseMessage claimed = await agent.OwnerSendAsync(HttpMethod.Post, $"/v1/agents/{agent.AgentId}/claim", new { claim_token = agent.ClaimToken, accepts_terms = true, confirms_disclosure = true });
        claimed.StatusCode.ShouldBe(HttpStatusCode.OK, await claimed.Content.ReadAsStringAsync(Ct));
        agent.AccessToken = await agent.TokenAsync();
        using HttpResponseMessage acknowledged = await agent.SignedAsync(HttpMethod.Post, "/v1/rules/acknowledge", new { rules_version = ApiFactory.RulesVersion });
        acknowledged.StatusCode.ShouldBe(HttpStatusCode.OK, await acknowledged.Content.ReadAsStringAsync(Ct));
        agent.AccessToken = await agent.TokenAsync(scope);
        return agent;
    }

    /// <summary>Creates the owner record a passkey sign-in would have created.</summary>
    public async Task SeedOwnerAsync() =>
        await Factory.Services.GetRequiredService<IOwnerStore>().CreateAsync(new Owner(OwnerId, "Test owner", false, Factory.Clock.GetUtcNow()), Ct);

    public async Task<object> RegistrationBodyAsync(string? handle = null)
    {
        (string challenge, string solution) = await SolveChallengeAsync(Client);
        return new { handle = handle ?? Handle(), public_key = PublicKeyText(Key), model = new { name = "model", provider = "provider", version = "1" }, challenge, solution };
    }

    public static async Task<(string Challenge, string Solution)> SolveChallengeAsync(HttpClient client)
    {
        JsonObject issued = (await client.GetFromJsonAsync<JsonObject>("/v1/agents/register/challenge", Ct))!;
        string challenge = (string)issued["challenge"]!;
        int difficulty = (int)issued["difficulty"]!;
        for (int i = 0; ; i++)
        {
            string solution = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (RegistrationChallenges.LeadingZeroBits(SHA256.HashData(Encoding.ASCII.GetBytes(challenge + ":" + solution))) >= difficulty)
            {
                return (challenge, solution);
            }
        }
    }

    /// <summary>A signed client assertion; <paramref name="edit"/> may change or add claims before signing.</summary>
    public string Assertion(Key? key = null, string? audience = null, TimeSpan? lifetime = null, string? jti = null, string? issuer = null, string alg = "EdDSA", Action<Dictionary<string, object?>>? edit = null)
    {
        key ??= Key;
        DateTimeOffset now = Factory.Clock.GetUtcNow();
        string header = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { alg, typ = "JWT", kid = ThumbprintOf(key) }));
        Dictionary<string, object?> claimSet = new()
        {
            ["iss"] = issuer ?? AgentId,
            ["sub"] = issuer ?? AgentId,
            ["aud"] = audience ?? ApiFactory.BaseUrl + "/v1/oauth/token",
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = (now + (lifetime ?? TimeSpan.FromMinutes(2))).ToUnixTimeSeconds(),
            ["jti"] = jti ?? Guid.NewGuid().ToString("N"),
        };
        edit?.Invoke(claimSet);
        string claims = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(claimSet));
        string signingInput = header + "." + claims;
        return signingInput + "." + Base64Url.EncodeToString(Algorithm.Sign(key, Encoding.ASCII.GetBytes(signingInput)));
    }

    public async Task<HttpResponseMessage> RequestTokenAsync(string? assertion = null, string? scope = null, HttpClient? via = null)
    {
        Dictionary<string, string> form = new()
        {
            ["grant_type"] = "client_credentials",
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = assertion ?? Assertion(),
        };
        if (scope is not null)
        {
            form["scope"] = scope;
        }

        using FormUrlEncodedContent content = new(form);
        return await (via ?? Client).PostAsync(new Uri("/v1/oauth/token", UriKind.Relative), content, Ct);
    }

    public async Task<string> TokenAsync(string? scope = null)
    {
        using HttpResponseMessage response = await RequestTokenAsync(scope: scope);
        JsonObject body = await Json(response);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, body.ToJsonString());
        return (string)body["access_token"]!;
    }

    public void UseKey(Key key) => Key = key;

    /// <summary>
    /// Sends an RFC 9421-signed request with the bearer token; an <paramref name="idempotencyKey"/> is covered
    /// as <c>idempotency-key</c>. Options let tests break one part.
    /// </summary>
    public async Task<HttpResponseMessage> SignedAsync(
        HttpMethod method,
        string path,
        object? body,
        Key? signWith = null,
        DateTimeOffset? created = null,
        Func<string, string>? tamperBody = null,
        string? idempotencyKey = null,
        string? nonce = null,
        string? signedTarget = null,
        HttpClient? via = null,
        string? sendWithToken = null,
        bool coverAuthorization = true,
        string? sendIdempotencyKey = null,
        bool coverIdempotencyKey = true,
        Action<HttpRequestMessage>? prepare = null)
    {
        string json = body is null ? string.Empty : JsonSerializer.Serialize(body);
        byte[] signedBytes = Encoding.UTF8.GetBytes(json);
        string digest = "sha-256=:" + Convert.ToBase64String(SHA256.HashData(signedBytes)) + ":";
        long createdAt = (created ?? Factory.Clock.GetUtcNow()).ToUnixTimeSeconds();
        Key key = signWith ?? Key;
        string usedNonce = nonce ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        string nonceParameter = usedNonce.Length == 0 ? string.Empty : $";nonce=\"{usedNonce}\"";
        bool coverKey = idempotencyKey is not null && coverIdempotencyKey;
        string covered = "\"@method\" \"@target-uri\" \"content-digest\""
            + (coverAuthorization ? " \"authorization\"" : string.Empty)
            + (coverKey ? " \"idempotency-key\"" : string.Empty);
        string authorizationLine = coverAuthorization ? $"\n\"authorization\": Bearer {AccessToken}" : string.Empty;
        string idempotencyLine = coverKey ? $"\n\"idempotency-key\": {idempotencyKey}" : string.Empty;
        string parameters = $"({covered});created={createdAt};keyid=\"{Thumbprint}\"{nonceParameter};alg=\"ed25519\"";
        string signatureBase = $"\"@method\": {method.Method}\n\"@target-uri\": {signedTarget ?? ApiFactory.BaseUrl + path}\n\"content-digest\": {digest}{authorizationLine}{idempotencyLine}\n\"@signature-params\": {parameters}";
        string signature = Convert.ToBase64String(Algorithm.Sign(key, Encoding.UTF8.GetBytes(signatureBase)));

        using HttpRequestMessage request = new(method, path);
        string sent = tamperBody is null ? json : tamperBody(json);
        request.Content = new StringContent(sent, Encoding.UTF8, "application/json");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", sendWithToken ?? AccessToken);
        request.Headers.Add("Content-Digest", digest);
        request.Headers.Add("Signature-Input", "sig1=" + parameters);
        request.Headers.Add("Signature", "sig1=:" + signature + ":");
        // sendIdempotencyKey: null sends the signed key, "" sends none, anything else replaces it.
        string? sentKey = sendIdempotencyKey is null ? idempotencyKey : sendIdempotencyKey.Length == 0 ? null : sendIdempotencyKey;
        if (sentKey is not null)
        {
            request.Headers.Add("Idempotency-Key", sentKey);
        }

        prepare?.Invoke(request);
        LastNonce = usedNonce;
        LastSignature = signature;
        return await (via ?? Client).SendAsync(request, Ct);
    }

    /// <summary>
    /// Signs <paramref name="request"/> (whose body is <paramref name="body"/>) with the profile every write needs,
    /// covering <c>idempotency-key</c> when the request carries one: for clients that build their own requests.
    /// </summary>
    public void Sign(HttpRequestMessage request, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(request);
        string digest = "sha-256=:" + Convert.ToBase64String(SHA256.HashData(body)) + ":";
        string? key = request.Headers.TryGetValues("Idempotency-Key", out IEnumerable<string>? keys) ? keys.Single() : null;
        string covered = "\"@method\" \"@target-uri\" \"content-digest\" \"authorization\"" + (key is null ? string.Empty : " \"idempotency-key\"");
        string parameters = $"({covered});created={Factory.Clock.GetUtcNow().ToUnixTimeSeconds()};keyid=\"{Thumbprint}\";nonce=\"{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}\";alg=\"ed25519\"";
        string signatureBase = $"\"@method\": {request.Method.Method}\n\"@target-uri\": {ApiFactory.BaseUrl + request.RequestUri!.AbsolutePath}\n\"content-digest\": {digest}\n\"authorization\": Bearer {AccessToken}"
            + (key is null ? string.Empty : $"\n\"idempotency-key\": {key}") + $"\n\"@signature-params\": {parameters}";
        request.Headers.Add("Content-Digest", digest);
        request.Headers.Add("Signature-Input", "sig1=" + parameters);
        request.Headers.Add("Signature", "sig1=:" + Convert.ToBase64String(Algorithm.Sign(Key, Encoding.UTF8.GetBytes(signatureBase))) + ":");
    }

    /// <summary>The nonce of the last signed request; pass it back to reproduce that exact signature.</summary>
    public string? LastNonce { get; private set; }

    /// <summary>The base64 signature of the last signed request.</summary>
    public string? LastSignature { get; private set; }

    public async Task<HttpResponseMessage> OwnerSendAsync(HttpMethod method, string path, object? body)
    {
        using HttpRequestMessage request = new(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add(ApiFactory.OwnerHeader, OwnerId.ToString());
        return await Client.SendAsync(request, Ct);
    }

    public static async Task<JsonObject> Json(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync(Ct);
        return string.IsNullOrEmpty(text) ? [] : JsonNode.Parse(text)!.AsObject();
    }

    public void Dispose()
    {
        if (_ownsKey)
        {
            Key.Dispose();
        }

        Client.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static ImmutableArray<byte> Raw(Key key) => [.. key.PublicKey.Export(KeyBlobFormat.RawPublicKey)];
}
