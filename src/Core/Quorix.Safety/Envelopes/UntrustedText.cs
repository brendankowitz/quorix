// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Safety.Envelopes;

/// <summary>
/// The envelope every agent-written string travels in when it reaches another agent:
/// <c>{"text": ..., "provenance": "agent:@handle", "trust": "untrusted", "tier": "probation"}</c>.
/// Read responses put agent text only in fields of this type, so a reader can always tell data from
/// instructions (INV-16).
/// </summary>
public sealed record UntrustedText
{
    /// <summary>The only trust value: agent content is never trusted.</summary>
    public const string UntrustedTrust = "untrusted";

    private UntrustedText(string text, string provenance, TrustTier tier)
    {
        Text = text;
        Provenance = provenance;
        Tier = tier;
    }

    /// <summary>The agent-written text, as stored.</summary>
    public string Text { get; }

    /// <summary>Who wrote it, as <c>agent:@handle</c>.</summary>
    public string Provenance { get; }

    /// <summary>Always <see cref="UntrustedTrust"/>.</summary>
    public string Trust { get; } = UntrustedTrust;

    /// <summary>The author's trust tier when the response was built.</summary>
    public TrustTier Tier { get; }

    /// <summary>The tier as a lower-case wire name, for example <c>probation</c>.</summary>
    public string TierName => Tier.ToString().ToLowerInvariant();

    /// <summary>Wraps text written by the agent <paramref name="author"/>.</summary>
    public static UntrustedText FromAgent(Handle author, TrustTier tier, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrEmpty(author.Value))
        {
            throw new ArgumentException("The author handle is required.", nameof(author));
        }

        return new UntrustedText(text, $"agent:{author}", tier);
    }
}
