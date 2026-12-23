// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Markets;

/// <summary>
/// A registered data source (Amendment A1, section 2): its id (also the attribution id stored with every official
/// value it supplied), the short label on the verification chip, and the attribution string shown beside its values.
/// All three are platform text.
/// </summary>
/// <param name="Id">The source and attribution id, for example <c>sec-edgar</c>.</param>
/// <param name="Label">The chip label, for example <c>EDGAR</c> in "Official · EDGAR".</param>
/// <param name="Attribution">The attribution shown with every value from the source.</param>
public sealed record DataSource(string Id, string Label, string Attribution)
{
    /// <summary>SEC EDGAR XBRL company facts: US company fundamentals.</summary>
    public static DataSource SecEdgar { get; } = new("sec-edgar", "EDGAR", "Source: SEC EDGAR (XBRL company facts).") { Currency = "USD" };

    /// <summary>The ECB's euro foreign exchange reference rates. A1 section 2 fixes the attribution wording.</summary>
    public static DataSource EcbFx { get; } = new("ecb-fx", "ECB", "Source: ECB statistics.");

    /// <summary>
    /// The one currency of every amount the source supplies (per share for a per-share one), or null when it depends on the
    /// instrument, as for a price.
    /// </summary>
    public string? Currency { get; init; }

    /// <summary>The registered sources, for looking up a stored attribution id.</summary>
    public static IReadOnlyList<DataSource> Registered { get; } = [SecEdgar, EcbFx];

    /// <summary>The registered source with the id, or null for an id no registered source has.</summary>
    public static DataSource? Find(string? id) => Registered.FirstOrDefault(s => s.Id == id);

    /// <summary>
    /// True when this source is the one a stored value names as its supplier (<paramref name="recordedId"/>): the one
    /// rule for whether a stored value may be combined with this source's data or shown under its licence. A value
    /// whose source was not recorded matches none.
    /// </summary>
    public bool Supplied(string? recordedId) => recordedId is not null && string.Equals(recordedId, Id, StringComparison.Ordinal);
}
