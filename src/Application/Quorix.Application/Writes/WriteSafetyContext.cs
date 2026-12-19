// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Writes;

/// <summary>
/// Per-request (lifetime-scope) hand-off from <c>SafetyBehavior</c> to <see cref="WriteCommitter"/>: a
/// quarantine the classifier asked for, which the committer carries in the accepted message and applies
/// with the write. Not thread-safe; one request uses it at a time. The host must resolve the mediator
/// from a fresh lifetime scope per request (see the project README), and <c>SafetyBehavior</c> clears it
/// before inspecting, so a request never inherits another's quarantine.
/// </summary>
public sealed class WriteSafetyContext
{
    private string? _quarantineReason;

    /// <summary>Asks the next commit in this request to quarantine the node it writes.</summary>
    public void RequestQuarantine(string reasonCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reasonCode);
        _quarantineReason = reasonCode;
    }

    /// <summary>Forgets any quarantine requested earlier in this scope.</summary>
    public void Clear() => _quarantineReason = null;

    /// <summary>The requested quarantine reason, cleared so it applies to one commit only.</summary>
    public string? TakeQuarantine()
    {
        string? reason = _quarantineReason;
        _quarantineReason = null;
        return reason;
    }
}
