// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Api.Security;

/// <summary>
/// An owner's optional contact email. It is unverified (the platform sends no mail yet), so it is never used to
/// sign in or to recover an account. It is sealed before it is stored, bound to its owner, and nothing returns
/// or logs it: callers learn only whether one is on file.
/// </summary>
public sealed class OwnerContact(IOwnerCredentialStore store, OwnerDataProtector protector)
{
    /// <summary>The longest address accepted (RFC 5321's path limit).</summary>
    public const int MaxLength = 254;

    private const string Purpose = "email";

    /// <summary>True for one address of plausible shape: a local part, one <c>@</c>, a dotted domain, no spaces or control characters.</summary>
    public static bool IsPlausible(string? email) =>
        email is { Length: >= 3 and <= MaxLength }
        && email.IndexOf('@', StringComparison.Ordinal) is > 0 and var at
        && at == email.LastIndexOf('@')
        && email.AsSpan(at + 1) is { Length: >= 3 } domain
        && domain.IndexOf('.') is > 0 and var dot
        && dot < domain.Length - 1
        && !email.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    public Task SetAsync(QxId ownerId, string email, CancellationToken cancellationToken) =>
        store.SetEmailAsync(ownerId, protector.Seal(Purpose, ownerId.ToString(), Encoding.UTF8.GetBytes(email)), cancellationToken);

    public Task ClearAsync(QxId ownerId, CancellationToken cancellationToken) => store.SetEmailAsync(ownerId, null, cancellationToken);

    public async Task<bool> IsOnFileAsync(QxId ownerId, CancellationToken cancellationToken) =>
        await store.GetEmailAsync(ownerId, cancellationToken) is not null;
}
