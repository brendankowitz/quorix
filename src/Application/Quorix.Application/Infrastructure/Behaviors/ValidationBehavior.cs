// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Infrastructure.Pipeline;
using Quorix.Application.Markets;
using Quorix.Application.Results;
using Quorix.Domain.Content;

namespace Quorix.Application.Infrastructure.Behaviors;

/// <summary>
/// Pipeline step 2: schema, size and time rules (INV-2, INV-15). Rejects, never truncates. Runs before
/// the safety rules so they only ever see bounded text.
/// </summary>
public sealed class ValidationBehavior<TRequest, TResponse>(TimeProvider timeProvider, IClaimDeadlines deadlines, IServerVocabulary vocabulary) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>, IValidatedRequest
    where TResponse : IQxResult<TResponse>
{
    public async Task<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(next);

        IReadOnlyList<ValidationError> errors = request.Validate(new ValidationContext(timeProvider.GetUtcNow(), deadlines, vocabulary));
        return errors.Count > 0 ? TResponse.FromFailure(QxError.Invalid(errors)) : await next();
    }
}
