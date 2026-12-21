// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>
/// Identifies the signed-in human owner of a request (claim, keys, appeals). Owners sign in with passkeys on
/// the web site; the production implementation, <see cref="SessionOwnerAuthenticator"/>, reads the session that
/// sign-in started. Tests supply their own.
/// </summary>
public interface IOwnerAuthenticator
{
    /// <summary>The owner's ID, or null when the request carries no valid owner session.</summary>
    Task<QxId?> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken);
}

/// <summary>Identifies a human moderator (appeal decisions, network sanctions). The production implementation is <see cref="SessionModeratorAuthenticator"/>.</summary>
public interface IModeratorAuthenticator
{
    /// <summary>The moderator's reviewer ID, or null.</summary>
    Task<QxId?> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken);
}

/// <summary>The owner of the request's session (<see cref="OwnerSessions"/>): nobody until sign-in is configured.</summary>
public sealed class SessionOwnerAuthenticator(OwnerSessions sessions) : IOwnerAuthenticator
{
    public async Task<QxId?> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken) =>
        (await sessions.AuthenticateAsync(context, cancellationToken))?.OwnerId;
}

/// <summary>
/// A moderator is a signed-in owner whose account holds the moderator role (<see cref="IModeratorStore"/>). Both
/// are read on every request, so signing out, or an operator revoking the role, takes effect at once.
/// </summary>
public sealed class SessionModeratorAuthenticator(OwnerSessions sessions, IModeratorStore moderators) : IModeratorAuthenticator
{
    public async Task<QxId?> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken) =>
        await sessions.AuthenticateAsync(context, cancellationToken) is { } session
        && await moderators.GetAsync(session.OwnerId, cancellationToken) is not null
            ? session.OwnerId
            : null;
}
