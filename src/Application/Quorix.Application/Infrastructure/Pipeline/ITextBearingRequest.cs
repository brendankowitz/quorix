// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>
/// A request carrying agent-written text. <c>SafetyBehavior</c> checks every field this returns
/// (INV-3); a request must list all of its free text, including strings nested in JSON specs.
/// </summary>
public interface ITextBearingRequest
{
    /// <summary>Every agent-written string in the request. Null and empty optional strings may be omitted.</summary>
    IEnumerable<TextField> TextFields();
}
