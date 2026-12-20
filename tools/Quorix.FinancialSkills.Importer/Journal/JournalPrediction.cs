// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>
/// A prediction record (<c>predictions/&lt;T&gt;-&lt;date&gt;-&lt;id&gt;.json</c>) whose identity fields parsed.
/// Optional fields are null when absent.
/// </summary>
/// <param name="File">Path relative to the journal root.</param>
/// <param name="Id">The record's id, <c>&lt;T&gt;-&lt;date&gt;-&lt;id&gt;</c>.</param>
/// <param name="Ticker">The ticker, upper-cased as valuekit does on load.</param>
/// <param name="MadeAt">The decision date.</param>
/// <param name="Kind"><c>evaluate</c>, <c>screen</c>, <c>thesis</c> or <c>audit</c>.</param>
/// <param name="Action"><c>BUY</c>, <c>HOLD</c>, <c>SELL</c>, <c>TRIM</c>, <c>WATCH</c> or <c>NO-ACTION</c>, as written.</param>
/// <param name="PriceAtCall">The price at the call.</param>
/// <param name="Benchmark">The benchmark ticker (SPY).</param>
/// <param name="BenchmarkAtCall">The benchmark level at the call.</param>
/// <param name="HorizonDays">The stated horizon.</param>
/// <param name="ReviewBy">The review date, which is also a speculative thesis's expiry.</param>
/// <param name="Claims">The claims, in file order.</param>
/// <param name="Rationale">The short why.</param>
/// <param name="Risks">What could go wrong.</param>
/// <param name="KillCriteria">What would end the thesis, in words.</param>
/// <param name="Inputs">The scalar <c>inputs</c> entries, rendered as written (lists and objects are reported, not kept).</param>
/// <param name="InputFiles">The <c>inputs.files</c> entries, hashed when the file exists inside the journal.</param>
/// <param name="Warnings">Fields of this record that were read but cannot be carried over.</param>
/// <param name="Errors">Fields of the record format that are present but malformed; the record is not published while there are any.</param>
public sealed record JournalPrediction(
    string File,
    string Id,
    string Ticker,
    DateOnly MadeAt,
    string? Kind,
    string? Action,
    decimal? PriceAtCall,
    string? Benchmark,
    decimal? BenchmarkAtCall,
    int? HorizonDays,
    DateOnly? ReviewBy,
    ImmutableArray<JournalClaim> Claims,
    string? Rationale,
    ImmutableArray<string> Risks,
    ImmutableArray<string> KillCriteria,
    ImmutableArray<KeyValuePair<string, string>> Inputs,
    ImmutableArray<JournalFileRef> InputFiles,
    ImmutableArray<ImportWarning> Warnings,
    ImmutableArray<ImportWarning> Errors);
