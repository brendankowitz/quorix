// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Application.Features.AddAgentKey;

/// <summary>The key's thumbprint (the <c>kid</c> of token assertions and the <c>keyid</c> of request signatures) and the key count.</summary>
public sealed record KeyAdded(NodeRef Agent, string Thumbprint, int KeyCount);
