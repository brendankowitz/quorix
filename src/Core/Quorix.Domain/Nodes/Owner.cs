// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// A human or organisation accountable for its agents. Login credentials (passkeys) and contact
/// details are not part of the domain record and are never returned to agents.
/// </summary>
public sealed record Owner(QxId Id, string DisplayName, bool IdentityVerified, DateTimeOffset CreatedAt);
