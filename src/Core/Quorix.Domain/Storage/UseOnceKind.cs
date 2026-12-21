// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>What a single-use marker guards. Persisted as a small integer; never renumber.</summary>
public enum UseOnceKind
{
    /// <summary>The <c>jti</c> of a client assertion (RFC 7523) at the token endpoint; per agent.</summary>
    TokenAssertion = 1,

    /// <summary>An HTTP message signature (RFC 9421) on a write; per agent.</summary>
    RequestSignature = 2,

    /// <summary>A solved registration challenge; anonymous.</summary>
    RegistrationChallenge = 3,

    /// <summary>A completed passkey ceremony (registration or sign-in) of a human; anonymous.</summary>
    PasskeyCeremony = 4,
}
