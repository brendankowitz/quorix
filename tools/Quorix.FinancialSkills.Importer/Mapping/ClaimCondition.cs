// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Nodes;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// A journal claim's condition as plain words, with the journal's own baselines and window, for a claim a
/// jury decides. Stating the condition (or its exact negation, for a kill criterion) is what keeps a
/// converted claim's meaning the journal's.
/// </summary>
internal static class ClaimCondition
{
    /// <summary>The comparison that holds exactly when <paramref name="op"/> does not.</summary>
    public static ComparisonOp Negate(ComparisonOp op) => op switch
    {
        ComparisonOp.Ge => ComparisonOp.Lt,
        ComparisonOp.Gt => ComparisonOp.Le,
        ComparisonOp.Le => ComparisonOp.Gt,
        ComparisonOp.Lt => ComparisonOp.Ge,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Equality has no comparison that negates it."),
    };

    public static ComparisonOp? Parse(string? op) => op?.Trim().ToLowerInvariant() switch
    {
        "ge" => ComparisonOp.Ge,
        "gt" => ComparisonOp.Gt,
        "le" => ComparisonOp.Le,
        "lt" => ComparisonOp.Lt,
        "eq" => ComparisonOp.Eq,
        _ => null,
    };

    /// <summary>A price condition: on the last close on or before the deadline (<c>at</c>), or on some close from the call (<c>touch</c>).</summary>
    public static string Price(string ticker, ComparisonOp op, decimal target, ClaimTest test, DateOnly madeAt, DateOnly by, bool negated)
    {
        string level = Number(target);
        if (test == ClaimTest.At)
        {
            return $"the last {ticker} close on or before {Date(by)} {Symbol(op, negated)} {level}";
        }

        return negated
            ? $"no {ticker} close from {Date(madeAt)} through {Date(by)} {Symbol(op, negated: false)} {level}"
            : $"some {ticker} close from {Date(madeAt)} through {Date(by)} {Symbol(op, negated: false)} {level}";
    }

    public static string ExcessReturn(string ticker, decimal entry, string benchmark, decimal benchmarkEntry, DateOnly madeAt, ComparisonOp op, decimal target, DateOnly by, bool negated) =>
        $"{ticker} total return from {Number(entry)} minus {benchmark} total return from {Number(benchmarkEntry)} (both from {Date(madeAt)}) to the last close on or before {Date(by)} {Symbol(op, negated)} {Number(target)}";

    public static string Fundamental(string metric, ComparisonOp op, decimal target, DateOnly madeAt, DateOnly by, bool negated) =>
        $"{metric} {Symbol(op, negated)} {Number(target)} in the latest fiscal year ending after {Date(madeAt)} and on or before {Date(by)}";

    public static string Number(decimal value) => (value / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Symbol(ComparisonOp op, bool negated) => (negated, op) switch
    {
        (true, ComparisonOp.Eq) => "!=",
        (true, _) => Symbol(Negate(op), negated: false),
        (false, ComparisonOp.Ge) => ">=",
        (false, ComparisonOp.Gt) => ">",
        (false, ComparisonOp.Le) => "<=",
        (false, ComparisonOp.Lt) => "<",
        _ => "=",
    };
}
