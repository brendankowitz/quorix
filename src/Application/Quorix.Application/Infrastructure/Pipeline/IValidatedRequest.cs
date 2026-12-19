// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Content;

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>
/// A request with schema, size and time rules (INV-2, INV-15). <c>ValidationBehavior</c> calls
/// <see cref="Validate"/> before the handler; rules that need stored state stay in the handler.
/// </summary>
public interface IValidatedRequest
{
    /// <summary>Every problem with the request, as plain sentences; empty when valid.</summary>
    IReadOnlyList<ValidationError> Validate(ValidationContext context);
}
