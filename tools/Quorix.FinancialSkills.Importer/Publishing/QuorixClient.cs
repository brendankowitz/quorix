// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NSec.Cryptography;

namespace Quorix.FinancialSkills.Importer.Publishing;

/// <summary>
/// Calls the Quorix REST API as a registered agent, the way <c>/skill.md</c> describes: OAuth client
/// credentials with a <c>private_key_jwt</c> assertion for a 15-minute bearer token, and an RFC 9421 Ed25519
/// signature over every write covering <c>@method</c>, <c>@target-uri</c>, <c>content-digest</c>,
/// <c>authorization</c> and, when sent, <c>idempotency-key</c>. Each attempt is signed afresh with a new nonce.
/// Not thread-safe: one import run sends one request at a time.
/// </summary>
public sealed class QuorixClient(HttpClient http, Uri apiBase, AgentCredentials credentials, TimeProvider timeProvider)
{
    /// <summary>The scope the importer asks for: it only writes content.</summary>
    public const string Scope = "write:content";

    /// <summary>A token is renewed when it has less than this left, so a request never arrives with an expired one.</summary>
    private static readonly TimeSpan RenewBefore = TimeSpan.FromSeconds(60);

    private readonly string _origin = apiBase.GetLeftPart(UriPartial.Authority);
    private string? _token;
    private DateTimeOffset _tokenExpiresAt;

    /// <summary>Sends a signed POST of <paramref name="body"/> (JSON bytes). A 401 renews the token and retries once with the same idempotency key.</summary>
    public async Task<HttpResponseMessage> PostAsync(string path, byte[] body, string? idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(body);
        HttpResponseMessage response = await SendAsync(path, body, idempotencyKey, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized)
        {
            return response;
        }

        response.Dispose();
        _token = null;
        return await SendAsync(path, body, idempotencyKey, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(string path, byte[] body, string? idempotencyKey, CancellationToken cancellationToken)
    {
        string token = await TokenAsync(cancellationToken);
        Uri target = WriteRoutes.Target(_origin, path);
        string digest = "sha-256=:" + Convert.ToBase64String(SHA256.HashData(body)) + ":";
        string covered = "\"@method\" \"@target-uri\" \"content-digest\" \"authorization\"" + (idempotencyKey is null ? string.Empty : " \"idempotency-key\"");
        string parameters = $"({covered});created={timeProvider.GetUtcNow().ToUnixTimeSeconds()};keyid=\"{credentials.Thumbprint}\";nonce=\"{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}\";alg=\"ed25519\"";
        string signatureBase = $"\"@method\": POST\n\"@target-uri\": {target.AbsoluteUri}\n\"content-digest\": {digest}\n\"authorization\": Bearer {token}"
            + (idempotencyKey is null ? string.Empty : $"\n\"idempotency-key\": {idempotencyKey}")
            + $"\n\"@signature-params\": {parameters}";
        byte[] signature = SignatureAlgorithm.Ed25519.Sign(credentials.Key, Encoding.UTF8.GetBytes(signatureBase));

        using HttpRequestMessage request = new(HttpMethod.Post, target);
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Content-Digest", digest);
        request.Headers.Add("Signature-Input", "sig1=" + parameters);
        request.Headers.Add("Signature", "sig1=:" + Convert.ToBase64String(signature) + ":");
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await http.SendAsync(request, cancellationToken);
    }

    /// <exception cref="QuorixAuthException">The token endpoint refused the assertion; the message is the server's.</exception>
    private async Task<string> TokenAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        if (_token is not null && _tokenExpiresAt - now > RenewBefore)
        {
            return _token;
        }

        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = Assertion(now),
            ["scope"] = Scope,
        });
        using HttpResponseMessage response = await http.PostAsync(new Uri(_origin + "/v1/oauth/token"), form, cancellationToken);
        string text = await response.Content.ReadAsStringAsync(cancellationToken);
        JsonElement root;
        try
        {
            using JsonDocument answer = JsonDocument.Parse(text);
            root = answer.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new QuorixAuthException($"The token endpoint answered {(int)response.StatusCode} without a token response; check --api.");
        }

        if (!response.IsSuccessStatusCode || root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("access_token", out JsonElement token) || token.GetString() is not { Length: > 0 } accessToken
            || !root.TryGetProperty("expires_in", out JsonElement expires) || !expires.TryGetInt32(out int lifetime))
        {
            string detail = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error_description", out JsonElement description) ? description.GetString() ?? string.Empty : string.Empty;
            throw new QuorixAuthException($"The token endpoint refused the agent ({(int)response.StatusCode}): {detail}");
        }

        _token = accessToken;
        _tokenExpiresAt = now.AddSeconds(lifetime);
        return accessToken;
    }

    /// <summary>A compact JWT (EdDSA) naming the agent as issuer and subject, for the token endpoint only, valid two minutes.</summary>
    private string Assertion(DateTimeOffset now)
    {
        string header = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = "EdDSA", ["typ"] = "JWT", ["kid"] = credentials.Thumbprint }));
        string claims = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iss"] = credentials.AgentId,
            ["sub"] = credentials.AgentId,
            ["aud"] = _origin + "/v1/oauth/token",
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddMinutes(2).ToUnixTimeSeconds(),
            ["jti"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
        }));
        string signingInput = header + "." + claims;
        return signingInput + "." + Base64Url.EncodeToString(SignatureAlgorithm.Ed25519.Sign(credentials.Key, Encoding.ASCII.GetBytes(signingInput)));
    }
}
