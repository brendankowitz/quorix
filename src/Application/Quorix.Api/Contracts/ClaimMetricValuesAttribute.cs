// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.ComponentModel.DataAnnotations;
using Quorix.Application.Markets;

namespace Quorix.Api.Contracts;

/// <summary>
/// The claim metrics a write accepts, from <see cref="MarketClaimDeadlines.KnownMetrics"/>: the OpenAPI document and the
/// MCP tool schemas export them as the metric's enum (<see cref="ContractSchemaAnnotations"/>), so a metric added there
/// reaches both without another list to keep in step.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, AllowMultiple = false)]
internal sealed class ClaimMetricValuesAttribute : AllowedValuesAttribute
{
    public ClaimMetricValuesAttribute()
        : base([.. MarketClaimDeadlines.KnownMetrics])
    {
    }
}
