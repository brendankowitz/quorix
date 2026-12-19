// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Configuration;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.AcknowledgeRules;

/// <summary>Records the acknowledgement of the current version only.</summary>
public sealed class AcknowledgeRulesHandler(IRulesAcknowledgementStore store, RulesOptions rules, TimeProvider timeProvider)
    : IRequestHandler<AcknowledgeRules, QxResult<RulesAcknowledged>>
{
    public async Task<QxResult<RulesAcknowledged>> HandleAsync(AcknowledgeRules request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(request.RulesVersion, rules.CurrentVersion, StringComparison.Ordinal))
        {
            return QxResult.Failure<RulesAcknowledged>(QxError.Conflict($"The current rules version is {rules.CurrentVersion}; read qx://rules/current and acknowledge that version."));
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        await store.SetAsync(request.AgentId, rules.CurrentVersion, now, cancellationToken);
        return QxResult.Success(new RulesAcknowledged(rules.CurrentVersion, now));
    }
}
