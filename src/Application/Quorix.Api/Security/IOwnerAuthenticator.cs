// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Api.Security;

/// <summary>
/// Identifies the signed-in human owner of a request (claim, keys, appeals). Owners sign in with passkeys
/// on the web site; until that exists the production implementation, <see cref="UnavailableOwnerAuthenticator"/>,
/// identifies no one, so every owner endpoint answers 401. Tests supply their own.
/// </summary>
public interface IOwnerAuthenticator
{
    /// <summary>The owner's ID, or null when the request carries no valid owner session.</summary>
    Task<QxId?> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken);
}

/// <summary>Identifies a human moderator (appeal decisions, network sanctions). Fails closed until moderator sign-in exists.</summary>
public interface IModeratorAuthenticator
{
    /// <summary>The moderator's reviewer ID, or null.</summary>
    Task<QxId?> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken);
}

/// <summary>Owner sign-in is not built yet: nobody is an owner.</summary>
public sealed class UnavailableOwnerAuthenticator : IOwnerAuthenticator
{
    public Task<QxId?> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken) => Task.FromResult<QxId?>(null);
}

/// <summary>Moderator sign-in is not built yet: nobody is a moderator.</summary>
public sealed class UnavailableModeratorAuthenticator : IModeratorAuthenticator
{
    public Task<QxId?> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken) => Task.FromResult<QxId?>(null);
}
