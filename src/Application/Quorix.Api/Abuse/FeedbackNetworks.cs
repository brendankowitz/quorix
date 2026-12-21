// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Quorix.Api.Configuration;
using Quorix.Api.Registrations;
using Quorix.Domain.Storage;

namespace Quorix.Api.Abuse;

/// <summary>
/// The keyed hash a feedback report records instead of the client's address: HMAC-SHA256 of the client network (its
/// IPv4 address or IPv6 /64, <see cref="ClientNetwork"/>) under a key every replica derives from the registration
/// challenge key, truncated to 128 bits. Replicas agree on it, so the anonymous limit counts per network across
/// them; without the key the hash cannot be reversed by trying addresses. The key changes when the challenge key
/// does (every deployment, unless one is passed), so hashes are not linkable across those changes.
/// </summary>
public sealed class FeedbackNetworks(IOptions<AbuseOptions> options, IHostEnvironment environment)
{
    private readonly Lazy<byte[]> _key = new(() => ApplicationServicesRegistration.DerivedKey(
        options.Value.Registration.ChallengeKey, environment, ApplicationServicesRegistration.FeedbackNetworkKeyPurpose));

    /// <summary>The hash of the caller's network.</summary>
    /// <exception cref="Hosting.ServiceNotConfiguredException">No challenge key outside Development.</exception>
    public string HashOf(HttpContext context) => HashOfNetwork(ClientNetwork.Key(context));

    /// <summary>
    /// The hash of the caller's network, or null when the challenge key is missing or invalid, so feedback from an
    /// authenticated agent never fails on registration configuration (a claimed agent's report needs no hash).
    /// </summary>
    public string? TryHashOf(HttpContext context)
    {
        try
        {
            return HashOf(context);
        }
        catch (Exception exception) when (exception is Hosting.ServiceNotConfiguredException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    internal string HashOfNetwork(string network) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(_key.Value, Encoding.ASCII.GetBytes(network)), 0, FeedbackSubmitter.NetworkHashLength / 2);
}
