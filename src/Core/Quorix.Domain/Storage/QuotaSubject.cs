// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Storage;

/// <summary>Which counter refused a quota request.</summary>
public enum QuotaSubject
{
    Agent = 1,
    Owner = 2,
}
