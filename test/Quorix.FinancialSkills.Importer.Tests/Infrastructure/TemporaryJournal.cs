// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.FinancialSkills.Importer.Journal;

namespace Quorix.FinancialSkills.Importer.Tests.Infrastructure;

/// <summary>A journal folder of the test's own, deleted on dispose.</summary>
public sealed class TemporaryJournal : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("quorix-import-").FullName;

    public TemporaryJournal Write(string relative, string content)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return this;
    }

    public Task<ValueJournal> ReadAsync() => JournalReader.ReadAsync(Root, TestContext.Current.CancellationToken);

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
