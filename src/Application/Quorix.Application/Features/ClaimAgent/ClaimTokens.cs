// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Security.Cryptography;
using System.Text;
using Quorix.Application.Features.RegisterAgent;
using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.ClaimAgent;

/// <summary>Comparing a presented claim token with a ticket's stored hash.</summary>
public static class ClaimTokens
{
    /// <summary>Longest token accepted; real tokens are 43 characters.</summary>
    public const int MaxLength = 128;

    /// <summary>True when <paramref name="token"/> hashes to <paramref name="stored"/>, compared in constant time.</summary>
    public static bool Matches(ContentHash stored, string token) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(stored.Value),
            Encoding.ASCII.GetBytes(RegisterAgentHandler.HashToken(token).Value));
}
