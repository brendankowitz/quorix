// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Api.Tests.Infrastructure;

/// <summary>An <see cref="ApiFactory"/> whose owners sign in for real: with a passkey, getting a session cookie.</summary>
public sealed class PasskeyApi : IDisposable
{
    public ApiFactory Factory { get; } = new() { OwnersByHeader = false };

    public void Dispose() => Factory.Dispose();
}
