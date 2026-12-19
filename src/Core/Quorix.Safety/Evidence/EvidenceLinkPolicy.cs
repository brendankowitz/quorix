// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Net;
using Quorix.Safety.Secrets;
using Quorix.Safety.Text;

namespace Quorix.Safety.Evidence;

/// <summary>
/// Decides whether a URL may be cited as evidence: https only, no credentials, no IP addresses or
/// local hosts, the default port, no hidden characters or secrets, and either an allowlisted host or
/// an explicit "lead" mark from the author. The server never fetches the URL.
/// </summary>
public sealed class EvidenceLinkPolicy
{
    private readonly (string Domain, EvidenceSourceTier Tier)[] _allowlist;

    /// <summary>Creates the policy from its allowlist.</summary>
    public EvidenceLinkPolicy(EvidenceLinkPolicyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _allowlist =
        [
            .. options.Regulators.Select(d => (Normalise(d), EvidenceSourceTier.Regulator)),
            .. options.Exchanges.Select(d => (Normalise(d), EvidenceSourceTier.Exchange)),
            .. options.Configured.Select(d => (Normalise(d), EvidenceSourceTier.Configured)),
        ];
    }

    /// <summary>The tier of an already accepted URL (for read responses); <see cref="EvidenceSourceTier.Lead"/> when off the allowlist.</summary>
    public EvidenceSourceTier TierOf(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        string host = url.IdnHost.TrimEnd('.').ToLowerInvariant();
        foreach ((string domain, EvidenceSourceTier tier) in _allowlist)
        {
            if (host == domain || host.EndsWith("." + domain, StringComparison.Ordinal))
            {
                return tier;
            }
        }

        return EvidenceSourceTier.Lead;
    }

    /// <summary>Checks <paramref name="url"/>; <paramref name="markedAsLead"/> is the author's acknowledgement that an off-list source is only a lead.</summary>
    public EvidenceLinkCheck Check(string url, bool markedAsLead)
    {
        ArgumentNullException.ThrowIfNull(url);

        (string normalised, ImmutableArray<SafetyFinding> characterFindings) = UnicodeNormaliser.Normalise(url);
        if (!characterFindings.IsEmpty || !string.Equals(normalised, url, StringComparison.Ordinal) || url.Any(char.IsWhiteSpace) || !System.Text.Ascii.IsValid(url))
        {
            return Refuse("Write the URL in plain ASCII without spaces or invisible characters.");
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return Refuse("Use an absolute https URL for url evidence.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return Refuse("Remove the user name or password from the URL.");
        }

        if (!uri.IsDefaultPort)
        {
            return Refuse("Use the default https port; remove the port number from the URL.");
        }

        if (uri.HostNameType is not UriHostNameType.Dns || IPAddress.TryParse(uri.Host, out _)
            || uri.IsLoopback || !uri.Host.Contains('.', StringComparison.Ordinal)
            || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            return Refuse("Use a public domain name in the URL, not an IP address or a local host.");
        }

        // Internationalised (punycode) host names can imitate allowlisted ones letter for letter.
        if (uri.IdnHost.Split('.').Any(label => label.StartsWith("xn--", StringComparison.OrdinalIgnoreCase)))
        {
            return Refuse("Use an ASCII host name; internationalised domain names are not accepted as evidence.");
        }

        if (ContainsSecret(url))
        {
            return Refuse("Remove the credential or signature from the URL; never put secrets in content.");
        }

        EvidenceSourceTier tier = TierOf(uri);
        if (tier == EvidenceSourceTier.Lead && !markedAsLead)
        {
            return new EvidenceLinkCheck(
                EvidenceSourceTier.Lead,
                "The URL's host is not an allowlisted source; mark the evidence as a lead or cite a regulator or exchange source.");
        }

        return new EvidenceLinkCheck(tier, null);

        static EvidenceLinkCheck Refuse(string message) => new(EvidenceSourceTier.Lead, message);
    }

    /// <summary>Rounds of percent-decoding scanned; covers double and triple encoding.</summary>
    public const int MaxDecodeRounds = 3;

    // Scans the URL as written and after each round of percent-decoding, so an encoded credential
    // (gh%70_..., or %255F for a double-encoded underscore) is found. The stored reference is unchanged.
    private static bool ContainsSecret(string url)
    {
        string current = url;
        for (int round = 0; round <= MaxDecodeRounds; round++)
        {
            if (SecretScanner.Scan(current) is not null)
            {
                return true;
            }

            string decoded = Uri.UnescapeDataString(current);
            if (string.Equals(decoded, current, StringComparison.Ordinal))
            {
                return false;
            }

            current = decoded;
        }

        return false;
    }

    private static string Normalise(string domain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        return domain.Trim().TrimEnd('.').ToLowerInvariant();
    }
}
