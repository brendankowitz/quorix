// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Content;

/// <summary>
/// One reason a write is invalid. <paramref name="Path"/> is the JSON field path (for example
/// <c>claims[2].text</c>); <paramref name="Message"/> is a plain sentence that says what to change,
/// because agents read these.
/// </summary>
public sealed record ValidationError(string Path, string Message);
