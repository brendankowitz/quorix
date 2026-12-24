// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json;
using Quorix.Domain.Resolution;

namespace Quorix.Application.Reads;

/// <summary>
/// The attesters' (or, in a budget of their own, the trusted verifiers') reports one request may still list, over all the claims it reads, and how many it may still look at:
/// each costs several storage reads for its author's standing, whether it can be shown or not. The attesters' own words
/// have a maximum of their own, because a character outside ASCII takes up to 12 in JSON. Not thread-safe; a
/// request reads its claims one after another, as its caches need (<see cref="ReadVisibility"/>).
/// </summary>
/// <param name="reports">The reports the whole request may list; 0 lists none.</param>
public sealed class ReportBudget(int reports)
{
    /// <summary>How many reports a request looks at per report it may list, at most: hidden ones leave their place to others.</summary>
    public const int CandidatesPerReport = 4;

    /// <summary>
    /// The most characters of JSON the attesters' own words take in one answer. Two of the longest histories fit (four
    /// sources of 200 characters, each at most 12 in JSON, and their units), so a claim asked for alone, with at least two
    /// reports, always lists one besides the caller's own, and its cursor always moves on.
    /// </summary>
    public const int MaxText = 20_000;

    private int _reports = reports;
    private int _text = MaxText;
    private bool _full;
    private int _candidates = reports * CandidatesPerReport;

    /// <summary>An even share of what is left for the next of <paramref name="claims"/> claims, rounded up; what it leaves goes to those after it.</summary>
    internal int Share(int claims) => (_reports + Math.Max(claims, 1) - 1) / Math.Max(claims, 1);

    /// <summary>How many more reports to read for <paramref name="places"/> free places on a list.</summary>
    internal int Room(int places) => _full ? 0 : Math.Min(places, _candidates);

    /// <summary>Takes the room for a report's own words. The first that does not fit ends the lists of the whole request.</summary>
    internal bool TryFit(AttestationRecord record) => TryFit([record.First.Report, .. record.Corrections.Select(c => c.Report)]);

    /// <summary>Takes a place and the room for one trusted verifier's report; false when either is used up.</summary>
    internal bool TryList(AttestedReport report)
    {
        if (_reports <= 0 || _full || !TryFit([report]))
        {
            return false;
        }

        _reports--;
        return true;
    }

    private bool TryFit(IReadOnlyList<AttestedReport> reports)
    {
        int size = reports.Sum(r => JsonEncodedText.Encode(r.SourceRef).EncodedUtf8Bytes.Length + (r.Unit?.Length ?? 0));
        _full = size > _text;
        _text -= _full ? 0 : size;
        return !_full;
    }

    /// <summary>Counts one report looked at, and listed when <paramref name="shown"/>.</summary>
    internal void Spend(bool shown)
    {
        _candidates--;
        _reports -= shown ? 1 : 0;
    }
}
