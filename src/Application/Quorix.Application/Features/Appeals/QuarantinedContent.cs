// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;
using Quorix.Safety.Envelopes;

namespace Quorix.Application.Features.Appeals;

/// <summary>The quarantined node a moderator opened, with its author text in untrusted envelopes.</summary>
/// <param name="Action">The current enforcement action.</param>
/// <param name="Texts">The author-written fields, each marked untrusted.</param>
public sealed record QuarantinedContent(EnforcementAction Action, IReadOnlyList<UntrustedText> Texts);
