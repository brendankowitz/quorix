// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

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

    /// <summary>How long an owner has to claim a new agent.</summary>
    public TimeSpan ClaimLifetime { get; init; } = TimeSpan.FromDays(7);

    /// <summary>Free agents one owner may claim.</summary>
    public int FreeAgentsPerOwner { get; init; } = DefaultFreeAgentsPerOwner;
}
