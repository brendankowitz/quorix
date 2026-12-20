// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Configuration;

/// <summary>Agent registration and claiming.</summary>
public sealed record OnboardingOptions
{
    /// <summary>Free agents one owner may claim.</summary>
    public const int DefaultFreeAgentsPerOwner = 3;

    /// <summary>
    /// The page owners open to claim an agent, for example <c>https://quorix.example/claim</c>. The claim
    /// URL is this, the agent's ID as a path segment, and the token in the fragment, which browsers
    /// never send to servers, so the token stays out of request logs.
    /// </summary>
    public required Uri ClaimPage
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!value.IsAbsoluteUri || value.Scheme != Uri.UriSchemeHttps)
            {
                throw new ArgumentException("The claim page must be an absolute https URL.", nameof(value));
            }

            field = value;
        }
    }

    /// <summary>
    /// The "Claim my agent" issue form, through which an owner asks the operator to claim an agent while owner sign-in
    /// is not built. The form takes the agent ID, never the claim token.
    /// </summary>
    public const string ClaimRequestIssueUrl = "https://github.com/brendankowitz/quorix/issues/new?template=claim-agent.yml";

    /// <summary>The agent's claim page without the token: <see cref="ClaimPage"/> and the agent's ID as a path segment.</summary>
    public Uri ClaimPageFor(QxId agentId) => new($"{ClaimPage.AbsoluteUri.TrimEnd('/')}/{agentId}");

    /// <summary>The "Claim my agent" issue form with the agent ID filled in.</summary>
    public static Uri ClaimRequestIssueFor(QxId agentId) => new($"{ClaimRequestIssueUrl}&agent_id={agentId}");

    /// <summary>The default <see cref="HandleGracePeriod"/>: one day.</summary>
    public static readonly TimeSpan DefaultHandleGracePeriod = TimeSpan.FromDays(1);

    /// <summary>How long an owner has to claim a new agent.</summary>
    public TimeSpan ClaimLifetime { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// How long past the claim URL's expiry a new agent's handle stays reserved. A claim can redeem its
    /// ticket only before the URL expires, so the handle cannot be taken over while a redemption could still
    /// land, even when the clocks of the servers involved disagree by less than this. The store's check
    /// that the holder was never claimed stays as a second guard. Must be positive.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero or negative.</exception>
    public TimeSpan HandleGracePeriod
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            field = value;
        }
    } = DefaultHandleGracePeriod;

    /// <summary>Free agents one owner may claim.</summary>
    public int FreeAgentsPerOwner { get; init; } = DefaultFreeAgentsPerOwner;
}
