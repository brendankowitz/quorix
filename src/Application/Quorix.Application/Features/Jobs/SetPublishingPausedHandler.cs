// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Microsoft.Extensions.Logging;
using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

public sealed partial class SetPublishingPausedHandler(IMaintenanceStore maintenance, ILogger<SetPublishingPausedHandler> logger)
    : IRequestHandler<SetPublishingPaused, QxResult<JobRun>>
{
    public async Task<QxResult<JobRun>> HandleAsync(SetPublishingPaused request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await maintenance.SetPublishingPausedAsync(request.Paused, cancellationToken);
        LogSet(logger, request.Paused);
        return QxResult.Success(new JobRun(1, Finished: true));
    }

    [LoggerMessage(EventId = 3035, Level = LogLevel.Warning, Message = "Publishing paused: {Paused}. While paused, every agent write is refused with publishing_paused (503).")]
    private static partial void LogSet(ILogger logger, bool paused);
}
