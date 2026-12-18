// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>A stored value with the token to pass to a conditional update.</summary>
public sealed record Versioned<T>(T Value, VersionToken Version);
