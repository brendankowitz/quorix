// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Storage;

namespace Quorix.Application.Search;

/// <summary>
/// Finds the positions that every one of several word lists holds, newest first. Each list is read from the furthest
/// position reached so far, so a rare word skips most of a common word's list. It stops after <see cref="MaxReads"/>
/// list reads, and <see cref="Resume"/> then says where the next page goes on.
/// </summary>
internal sealed class SearchWalk(ISearchWordStore index, IReadOnlyList<string> words, string? from)
{
    /// <summary>The most list reads one walk makes.</summary>
    public const int MaxReads = 20;

    /// <summary>Rows asked for in one read.</summary>
    public const int RowsPerRead = 50;

    private readonly WordList[] _lists = [.. words.Select(w => new WordList(w))];

    /// <summary>List reads made so far.</summary>
    public int Reads { get; private set; }

    /// <summary>Where the walk goes on from, or null once a list ended: nothing later can match.</summary>
    public string? Resume { get; private set; } = from;

    /// <summary>The position just after <paramref name="position"/>: "!" sorts before every character a position holds.</summary>
    public static string After(string position) => position + "!";

    /// <summary>
    /// The next position every list holds, with each list's row for it; null when a list ended or the reads ran out.
    /// </summary>
    public async Task<IReadOnlyList<SearchRow>?> NextAsync(CancellationToken cancellationToken)
    {
        string? target = Resume;
        while (true)
        {
            foreach (WordList list in _lists)
            {
                if (!await SeekAsync(list, target, cancellationToken))
                {
                    Resume = list.Ended ? null : target;
                    return null;
                }

                target = list.Current.Position;
            }

            if (_lists.All(l => l.Current.Position == target))
            {
                Resume = After(target!);
                return [.. _lists.Select(l => l.Current)];
            }
        }
    }

    /// <summary>Moves a list to its first row at or after <paramref name="target"/>; false when it has none or may not be read again.</summary>
    private async Task<bool> SeekAsync(WordList list, string? target, CancellationToken cancellationToken)
    {
        while (list.Next < list.Rows.Count && target is not null && string.CompareOrdinal(list.Current.Position, target) < 0)
        {
            list.Next++;
        }

        if (list.Next < list.Rows.Count)
        {
            return true;
        }

        if (list.Ended || Reads == MaxReads)
        {
            return false;
        }

        Reads++;
        list.Rows = await index.ListAsync(list.Word, target, RowsPerRead, cancellationToken);
        list.Next = 0;
        list.LastRead = list.Rows.Count < RowsPerRead;
        return list.Rows.Count > 0;
    }

    private sealed class WordList(string word)
    {
        public string Word { get; } = word;

        public IReadOnlyList<SearchRow> Rows { get; set; } = [];

        public int Next { get; set; }

        /// <summary>True when the list has no rows after <see cref="Rows"/>.</summary>
        public bool LastRead { get; set; }

        public bool Ended => LastRead && Next >= Rows.Count;

        public SearchRow Current => Rows[Next];
    }
}
