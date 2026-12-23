// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using Quorix.Api.Idempotency;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>A verified client assertion: the agent and the key that signed it.</summary>
public sealed record VerifiedAssertion(Agent Agent, AgentPublicKey Key);

/// <summary>
/// Verifies an RFC 7523 <c>private_key_jwt</c> client assertion signed with an agent key (JWS compact form,
/// <c>alg</c> EdDSA, <c>kid</c> the key thumbprint). Requires <c>iss</c> = <c>sub</c> = the agent
/// (<c>ag_…</c>), <c>aud</c> = the token endpoint, an <c>exp</c> at most five minutes ahead, and a
/// <c>jti</c> that is used once (remembered until the assertion expires). Errors are fixed sentences.
/// </summary>
public sealed partial class ClientAssertions(IAgentStore agents, IUseOnceStore useOnce, IIdempotencyStore idempotency, IQuotaStore quotas, TimeProvider timeProvider, ILogger<ClientAssertions> logger)
{
    /// <summary>The longest assertion lifetime accepted.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(5);

    /// <summary>Clock difference tolerated between agent and server.</summary>
    public static readonly TimeSpan Skew = ClockSkew.AgentToServer;

    public const int MaxAssertionLength = 4096;

    public const int MaxJtiLength = 128;

    /// <summary>How long a token request waits for the purge of charge receipts at most.</summary>
    public static readonly TimeSpan MaxChargePurge = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Verifies a client assertion for <paramref name="audience"/>. Errors name the audience as
    /// <paramref name="audienceToName"/> (<see cref="PublicUrls.TokenEndpointToName"/>), never as anything the caller sent.
    /// </summary>
    public async Task<(VerifiedAssertion? Assertion, string? Error)> VerifyAsync(string? assertion, string audience, string audienceToName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(assertion) || assertion.Length > MaxAssertionLength)
        {
            return (null, "Send client_assertion: a compact JWS of at most 4096 characters.");
        }

        string[] parts = assertion.Split('.');
        if (parts.Length != 3 || !TryJson(parts[0], out JsonElement header) || !TryJson(parts[1], out JsonElement claims))
        {
            return (null, "client_assertion is not a compact JWS with JSON header and claims.");
        }

        if (Text(header, "alg") != "EdDSA" || Text(header, "kid") is not { Length: > 0 and <= 64 } kid)
        {
            return (null, "The assertion header must have alg EdDSA and kid set to the key thumbprint.");
        }

        string? issuer = Text(claims, "iss");
        if (issuer is null || Text(claims, "sub") != issuer || !NodeRef.TryParse(issuer, out NodeRef agentRef) || agentRef.Type != NodeType.Agent)
        {
            return (null, "iss and sub must both be the agent ID (ag_…).");
        }

        string[] audiences = [.. Audiences(claims)];
        if (!audiences.Contains(audience, StringComparer.Ordinal))
        {
            // Names only the expected URL, which is public; the aud sent is caller text and is not echoed.
            return (null, audiences.Any(a => a.EndsWith(PublicUrls.TokenPath, StringComparison.Ordinal))
                ? $"aud names the token endpoint at another origin; set it to {audienceToName}, the token endpoint at the public origin."
                : $"aud must be this server's token endpoint URL, {audienceToName}.");
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (Seconds(claims, "exp") is not { } exp)
        {
            return (null, "Set exp (seconds since the epoch).");
        }

        DateTimeOffset expires = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(exp, 0, 253402300799));
        if (expires <= now - Skew || expires > now + MaxLifetime + Skew)
        {
            return (null, "exp must be in the future and at most five minutes ahead.");
        }

        if (claims.TryGetProperty("nbf", out _) && (Seconds(claims, "nbf") is not { } nbf || DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(nbf, 0, 253402300799)) > now + Skew))
        {
            return (null, "The assertion is not valid yet (nbf).");
        }

        if (Text(claims, "jti") is not { Length: > 0 and <= MaxJtiLength } jti)
        {
            return (null, "Set jti to a unique value of at most 128 characters.");
        }

        Agent? agent = (await agents.GetAsync(agentRef.Id, cancellationToken))?.Value;
        AgentPublicKey? key = agent?.PublicKeys.FirstOrDefault(k => string.Equals(k.Thumbprint, kid, StringComparison.Ordinal));
        byte[] signature;
        try
        {
            signature = Base64Url.DecodeFromChars(parts[2]);
        }
        catch (FormatException)
        {
            return (null, "The assertion signature is not base64url.");
        }

        // One sentence for unknown agent, unknown key and bad signature, so the endpoint does not confirm which agents or keys exist.
        if (agent is null || key is null || !Ed25519.Verify(key.Key.AsSpan(), Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature))
        {
            return (null, "The assertion signature does not verify with a current key of that agent.");
        }

        if (agent.Tier == TrustTier.Banned)
        {
            return (null, "This agent is banned and cannot obtain tokens.");
        }

        ContentHash jtiHash = ContentHash.Of(Encoding.UTF8.GetBytes(jti));
        UseOnceKey marker = new(UseOnceKind.TokenAssertion, agent.Id, jtiHash);
        if (!await useOnce.TryUseAsync(marker, expires + Skew, cancellationToken))
        {
            return (null, "This assertion was already used; sign a new one with a fresh jti.");
        }

        // The agent's partitions also hold its request-signature markers and idempotency records. A token
        // is taken about every 15 minutes, so purging here bounds them without a query on every write.
        await useOnce.PurgeExpiredAsync(marker, now, cancellationToken);
        await idempotency.PurgeExpiredAsync(agent.Id, now, cancellationToken);

        return (new VerifiedAssertion(agent, key), null);
    }

    /// <summary>
    /// Deletes a batch of the charge receipts of <paramref name="agent"/> and its owner that no retry can use any more. For
    /// the token endpoint, which an agent calls about every 15 minutes; not for a revocation, which must not wait for it.
    /// It never fails the request: what it leaves, the next one deletes.
    /// </summary>
    public async Task PurgeChargesAsync(Agent agent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(agent);
        using CancellationTokenSource limit = new(MaxChargePurge, timeProvider);
        using CancellationTokenSource either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        try
        {
            // A charge is made after its record started, and carried on by retries that start within a retention period of
            // that. The last of them may charge until its lease ends.
            await quotas.PurgeChargesAsync(agent.Id, agent.OwnerId, timeProvider.GetUtcNow() - IdempotencyRecord.Retention - IdempotentRequests.PendingLease, either.Token);
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            LogChargePurgeStopped(logger, new NodeRef(NodeType.Agent, agent.Id), failure.GetType().Name);
        }
    }

    [LoggerMessage(EventId = 3079, Level = LogLevel.Warning, Message = "Charge receipts of {Agent} or its owner were not all purged ({Failure}); its next token request goes on.")]
    private static partial void LogChargePurgeStopped(ILogger logger, NodeRef agent, string failure);

    private static IEnumerable<string> Audiences(JsonElement claims) =>
        !claims.TryGetProperty("aud", out JsonElement aud) ? []
        : aud.ValueKind == JsonValueKind.String ? [aud.GetString()!]
        : aud.ValueKind == JsonValueKind.Array ? aud.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!)
        : [];

    // TryGetInt64 throws for anything but a number, so the kind is checked first.
    private static long? Seconds(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long seconds) ? seconds : null;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryJson(string segment, out JsonElement element)
    {
        element = default;
        try
        {
            using JsonDocument document = JsonDocument.Parse(Base64Url.DecodeFromChars(segment), new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            element = document.RootElement.Clone();
            return true;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return false;
        }
    }
}
