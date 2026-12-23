// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Views;
using Quorix.Domain.Nodes;
using Quorix.Safety.Envelopes;

namespace Quorix.Application.Features.Appeals;

/// <summary>One labelled field of quarantined text.</summary>
/// <param name="Field">The field path.</param>
/// <param name="Text">The author text, marked untrusted.</param>
public sealed record QuarantinedField(string Field, UntrustedText Text);

/// <summary>The quarantined node a moderator opened, with its author text in untrusted envelopes.</summary>
/// <param name="Action">The current enforcement action.</param>
/// <param name="Version">The version whose write caused the quarantine, when that version is known.</param>
/// <param name="AllVersions">True when the quarantined version could not be identified and the newest versions are shown.</param>
/// <param name="Agent">Who wrote the text, for the provenance label; its moderation state covers the node and the author.</param>
/// <param name="Texts">The author-written fields, each marked untrusted.</param>
public sealed record QuarantinedContent(EnforcementAction Action, int? Version, bool AllVersions, AgentRef Agent, IReadOnlyList<QuarantinedField> Texts);
