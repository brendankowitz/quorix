// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>A job's durable to-do item: written before a step that cannot be repeated from its input, settled after its effect.</summary>
public sealed record JobObligation(string Key, string Value);
