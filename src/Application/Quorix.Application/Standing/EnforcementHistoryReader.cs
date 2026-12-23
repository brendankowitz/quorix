// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;

namespace Quorix.Application.Standing;

/// <summary>
/// Reads enforcement histories once per lifetime scope. A subject whose history is too long is remembered
/// for the rest of the request, and the same failure is thrown again without reading storage. Other
/// errors are not remembered. Histories are never shortened, so a remembered failure stays failed.
/// </summary>
public sealed class EnforcementHistoryReader(IEnforcementStore enforcement)
{
    private readonly IEnforcementStore _enforcement = enforcement ?? throw new ArgumentNullException(nameof(enforcement));
    private readonly Dictionary<NodeRef, EnforcementHistoryTooLongException> _tooLong = [];

    /// <summary>Every action recorded against <paramref name="subject"/>, newest first.</summary>
    /// <exception cref="EnforcementHistoryTooLongException">
    /// The history is too long to read. The same exception is thrown again for that subject in this scope.
    /// </exception>
    public async Task<IReadOnlyList<EnforcementAction>> ReadAllAsync(NodeRef subject, CancellationToken cancellationToken)
    {
        if (_tooLong.TryGetValue(subject, out EnforcementHistoryTooLongException? remembered))
        {
            throw remembered;
        }

        try
        {
            return await EnforcementHistory.ReadAllAsync(_enforcement, subject, cancellationToken);
        }
        catch (EnforcementHistoryTooLongException exception)
        {
            _tooLong[subject] = exception;
            throw;
        }
    }
}
