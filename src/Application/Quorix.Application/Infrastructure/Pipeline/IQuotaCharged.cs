// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>A request that consumes one unit of a quota, per agent and per owner (INV-13).</summary>
public interface IQuotaCharged : IAgentRequest
{
    /// <summary>The quota this request counts against.</summary>
    QuotaKind Quota { get; }
}
