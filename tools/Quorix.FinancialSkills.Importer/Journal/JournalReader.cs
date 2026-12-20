// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Quorix.FinancialSkills.Importer.Journal;

/// <summary>
/// Reads a <c>value-journal</c> folder as the financial-skills workspace reference lays it out. A file that
/// cannot be read is listed in <see cref="ValueJournal.Unreadable"/> and the rest are still read: unlike
/// <c>valuekit retro</c>, one bad file does not stop the import. Only reads; never writes to the journal.
/// </summary>
public static class JournalReader
{
    private static readonly string[] PredictionFields =
        ["id", "ticker", "madeAt", "kind", "action", "priceAtCall", "benchmark", "benchmarkAtCall", "horizonDays", "reviewBy", "claims", "inputs", "rationale", "risks", "killCriteria"];

    private static readonly string[] ClaimFields = ["id", "text", "metric", "op", "target", "by", "test"];

    private static readonly string[] AmendmentFields = ["fy", "field", "value", "source", "date", "note", "by"];

    /// <summary>Journal parts that exist for the agent's own use and have no Quorix object.</summary>
    private static readonly (string Path, string Why)[] NotImported =
    [
        ("workspace.json", "workspace settings are local"),
        ("INDEX.md", "the index is rebuilt from what Quorix stores"),
        ("ledger.jsonl", "decisions enter Quorix as the theses their prediction records describe"),
        ("research", "research notes are imported only as hashed dataset evidence when a prediction's inputs.files cites them"),
        ("reports", "reports are imported only as hashed dataset evidence when a prediction's inputs.files cites them"),
        ("theses", "thesis reports are imported only as hashed dataset evidence when a prediction's inputs.files cites them"),
        ("market", "Quorix stores no price series"),
        ("predictions/invalid", "files moved there were already judged malformed by the journal's owner"),
    ];

    /// <exception cref="DirectoryNotFoundException">The journal folder does not exist.</exception>
    public static async Task<ValueJournal> ReadAsync(string root, CancellationToken cancellationToken)
    {
        JournalFolder folder = new(root);
        List<UnreadableFile> unreadable = [];
        List<ImportWarning> warnings = [];
        foreach ((string path, string why) in NotImported)
        {
            if (File.Exists(Path.Combine(folder.Root, path)) || Directory.Exists(Path.Combine(folder.Root, path)))
            {
                warnings.Add(new ImportWarning(path, string.Empty, $"Not imported: {why}."));
            }
        }

        ImmutableArray<JournalPrediction>.Builder predictions = ImmutableArray.CreateBuilder<JournalPrediction>();
        foreach (string file in Files(folder, "predictions", "*.json", "predictions", unreadable))
        {
            JournalPrediction? prediction = await ReadPredictionAsync(folder, file, unreadable, cancellationToken);
            if (prediction is not null)
            {
                predictions.Add(prediction);
            }
        }

        ImmutableArray<JournalRetro>.Builder retros = ImmutableArray.CreateBuilder<JournalRetro>();
        foreach (string file in Files(folder, "retros", "*.md", "retrospective", unreadable))
        {
            string relative = folder.Relative(file);
            if (await ReadTextAsync(folder, file, "retrospective", unreadable, cancellationToken) is not { } text)
            {
                continue;
            }

            if (RetroMarkdown.Parse(relative, Path.GetFileNameWithoutExtension(file), text, out JournalRetro? retro, out string? reason))
            {
                retros.Add(retro);
            }
            else
            {
                unreadable.Add(new UnreadableFile(relative, "retrospective", string.Empty, reason));
            }
        }

        ImmutableArray<JournalLearning> learnings = [];
        string learningsFile = Path.Combine(folder.Root, "learnings.md");
        if (File.Exists(learningsFile) && await ReadTextAsync(folder, learningsFile, "learnings", unreadable, cancellationToken) is { } learningsText)
        {
            if (LearningsMarkdown.Parse(learningsText, out learnings, out bool hasHistory, out string? reason))
            {
                if (hasHistory)
                {
                    warnings.Add(new ImportWarning("learnings.md", "history", "Not imported: the dated history below the current list; Quorix keeps its own history of each learning."));
                }
            }
            else
            {
                unreadable.Add(new UnreadableFile("learnings.md", "learnings", string.Empty, reason));
            }
        }

        ImmutableArray<JournalAmendment>.Builder amendments = ImmutableArray.CreateBuilder<JournalAmendment>();
        foreach (string file in Files(folder, string.Empty, "*.amendments.json", "amendments", unreadable).Concat(Files(folder, "fundamentals", "*.amendments.json", "amendments", unreadable)))
        {
            await ReadAmendmentsAsync(folder, file, amendments, unreadable, warnings, cancellationToken);
        }

        return new ValueJournal(predictions.ToImmutable(), retros.ToImmutable(), learnings, amendments.ToImmutable(), [.. unreadable], [.. warnings]);
    }

    private static IReadOnlyList<string> Files(JournalFolder folder, string directory, string pattern, string kind, List<UnreadableFile> unreadable)
    {
        IReadOnlyList<string> files = folder.Files(directory, pattern, out string? problem);
        if (problem is not null)
        {
            unreadable.Add(new UnreadableFile(directory.Length == 0 ? "." : directory, kind, string.Empty, $"Not read: {problem}."));
        }

        return files;
    }

    private static async Task<string?> ReadTextAsync(JournalFolder folder, string file, string kind, List<UnreadableFile> unreadable, CancellationToken cancellationToken)
    {
        string relative = folder.Relative(file);
        if (!folder.TryOpen(file, out FileStream? stream, out string? problem))
        {
            unreadable.Add(new UnreadableFile(relative, kind, string.Empty, $"Not read: {problem}."));
            return null;
        }

        try
        {
            using StreamReader reader = new(stream);
            return await reader.ReadToEndAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            unreadable.Add(new UnreadableFile(relative, kind, string.Empty, $"Not read: the file cannot be read ({exception.Message})."));
            return null;
        }
        finally
        {
            await stream.DisposeAsync();
        }
    }

    /// <summary>The file parsed as JSON, or null with the reason recorded.</summary>
    private static async Task<JsonDocument?> ReadJsonAsync(JournalFolder folder, string file, string kind, string fix, List<UnreadableFile> unreadable, CancellationToken cancellationToken)
    {
        string relative = folder.Relative(file);
        if (!folder.TryOpen(file, out FileStream? stream, out string? problem))
        {
            unreadable.Add(new UnreadableFile(relative, kind, string.Empty, $"Not read: {problem}."));
            return null;
        }

        await using (stream)
        {
            try
            {
                return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            }
            catch (JsonException exception)
            {
                unreadable.Add(new UnreadableFile(relative, kind, string.Empty, $"Not valid JSON (line {exception.LineNumber + 1}); {fix}"));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                unreadable.Add(new UnreadableFile(relative, kind, string.Empty, $"Not read: the file cannot be read ({exception.Message})."));
            }

            return null;
        }
    }

    private static async Task<JournalPrediction?> ReadPredictionAsync(JournalFolder root, string file, List<UnreadableFile> unreadable, CancellationToken cancellationToken)
    {
        string relative = root.Relative(file);
        if (await ReadJsonAsync(root, file, "prediction", "fix the file or move it to predictions/invalid/.", unreadable, cancellationToken) is not { } document)
        {
            return null;
        }

        using (document)
        {
            JsonElement record = document.RootElement;
            if (record.ValueKind != JsonValueKind.Object)
            {
                unreadable.Add(new UnreadableFile(relative, "prediction", string.Empty, "A prediction record must be a JSON object."));
                return null;
            }

            List<ImportWarning> warnings = [];
            Fields fields = new(relative, string.Empty, record, warnings);
            string? id = fields.String("id");
            string? ticker = fields.String("ticker");
            DateOnly? madeAt = fields.Date("madeAt");
            foreach ((string name, string? value) in new[] { ("id", id), ("ticker", ticker), ("madeAt", madeAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) })
            {
                if (value is null)
                {
                    unreadable.Add(new UnreadableFile(relative, "prediction", name, $"Set {name}; a prediction record needs id, ticker and madeAt."));
                    return null;
                }
            }

            foreach (JsonProperty property in record.EnumerateObject().Where(p => !PredictionFields.Contains(p.Name, StringComparer.Ordinal)))
            {
                warnings.Add(new ImportWarning(relative, property.Name, "Not imported: the field is not part of the prediction record format."));
            }

            ImmutableArray<JournalClaim>.Builder claims = ImmutableArray.CreateBuilder<JournalClaim>();
            if (record.TryGetProperty("claims", out JsonElement claimArray) && claimArray.ValueKind == JsonValueKind.Array)
            {
                int index = 0;
                foreach (JsonElement claim in claimArray.EnumerateArray())
                {
                    claims.Add(ReadClaim(relative, index++, claim, warnings));
                }
            }
            else if (record.TryGetProperty("claims", out _))
            {
                warnings.Add(new ImportWarning(relative, "claims", "Not imported: claims must be an array."));
            }

            (ImmutableArray<KeyValuePair<string, string>> inputs, ImmutableArray<JournalFileRef> files) = await ReadInputsAsync(root, relative, record, warnings, cancellationToken);
            return new JournalPrediction(
                relative,
                id!,
                ticker!.Trim().ToUpperInvariant(),
                madeAt!.Value,
                fields.String("kind"),
                fields.String("action"),
                fields.Number("priceAtCall"),
                fields.String("benchmark"),
                fields.Number("benchmarkAtCall"),
                fields.Number("horizonDays") is { } days && decimal.IsInteger(days) && days is > 0 and < int.MaxValue ? (int)days : null,
                fields.Date("reviewBy"),
                claims.ToImmutable(),
                fields.String("rationale"),
                fields.Strings("risks"),
                fields.Strings("killCriteria"),
                inputs,
                files,
                [.. warnings]);
        }
    }

    private static JournalClaim ReadClaim(string file, int index, JsonElement claim, List<ImportWarning> warnings)
    {
        string path = $"claims[{index}]";
        if (claim.ValueKind != JsonValueKind.Object)
        {
            warnings.Add(new ImportWarning(file, path, "Not imported: a claim must be a JSON object."));
            return new JournalClaim(index, null, null, null, null, null, null, null);
        }

        foreach (JsonProperty property in claim.EnumerateObject().Where(p => !ClaimFields.Contains(p.Name, StringComparer.Ordinal)))
        {
            warnings.Add(new ImportWarning(file, $"{path}.{property.Name}", "Not imported: the field is not part of the claim format."));
        }

        Fields fields = new(file, path, claim, warnings);
        return new JournalClaim(index, fields.String("id"), fields.String("text"), fields.String("metric"), fields.String("op"), fields.Number("target"), fields.Date("by"), fields.String("test"));
    }

    private static async Task<(ImmutableArray<KeyValuePair<string, string>> Inputs, ImmutableArray<JournalFileRef> Files)> ReadInputsAsync(
        JournalFolder root, string file, JsonElement record, List<ImportWarning> warnings, CancellationToken cancellationToken)
    {
        if (!record.TryGetProperty("inputs", out JsonElement inputs) || inputs.ValueKind == JsonValueKind.Null)
        {
            return ([], []);
        }

        if (inputs.ValueKind != JsonValueKind.Object)
        {
            warnings.Add(new ImportWarning(file, "inputs", "Not imported: inputs must be an object."));
            return ([], []);
        }

        ImmutableArray<KeyValuePair<string, string>>.Builder values = ImmutableArray.CreateBuilder<KeyValuePair<string, string>>();
        ImmutableArray<JournalFileRef>.Builder files = ImmutableArray.CreateBuilder<JournalFileRef>();
        foreach (JsonProperty input in inputs.EnumerateObject())
        {
            if (input.Name == "files" && input.Value.ValueKind == JsonValueKind.Array)
            {
                int index = 0;
                foreach (JsonElement entry in input.Value.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } path)
                    {
                        files.Add(await HashInsideAsync(root, path, cancellationToken));
                    }
                    else
                    {
                        warnings.Add(new ImportWarning(file, $"inputs.files[{index}]", "Not imported: a file entry must be a path string."));
                    }

                    index++;
                }

                continue;
            }

            values.Add(new(input.Name, input.Value.ValueKind == JsonValueKind.String ? input.Value.GetString()! : input.Value.GetRawText()));
        }

        return (values.ToImmutable(), files.ToImmutable());
    }

    /// <summary>The cited file's SHA-256, or why it was not read (the importer never reads outside the journal).</summary>
    private static async Task<JournalFileRef> HashInsideAsync(JournalFolder root, string relative, CancellationToken cancellationToken)
    {
        if (!root.TryOpen(relative, out FileStream? stream, out string? problem))
        {
            return new JournalFileRef(relative, null, problem);
        }

        await using (stream)
        {
            try
            {
                return new JournalFileRef(relative, Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken)));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return new JournalFileRef(relative, null, $"the file cannot be read ({exception.Message})");
            }
        }
    }

    private static async Task ReadAmendmentsAsync(
        JournalFolder root, string file, ImmutableArray<JournalAmendment>.Builder amendments, List<UnreadableFile> unreadable, List<ImportWarning> warnings, CancellationToken cancellationToken)
    {
        string relative = root.Relative(file);
        if (await ReadJsonAsync(root, file, "amendments", "fix the file.", unreadable, cancellationToken) is not { } document)
        {
            return;
        }

        using (document)
        {
            JsonElement record = document.RootElement;
            List<ImportWarning> fileWarnings = [];
            string? ticker = record.ValueKind == JsonValueKind.Object ? new Fields(relative, string.Empty, record, fileWarnings).String("ticker") : null;
            if (ticker is null || !record.TryGetProperty("amendments", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            {
                unreadable.Add(new UnreadableFile(relative, "amendments", string.Empty, "An amendments file needs ticker and an amendments array."));
                return;
            }

            int index = 0;
            bool byReported = false;
            foreach (JsonElement entry in list.EnumerateArray())
            {
                string path = $"amendments[{index}]";
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    fileWarnings.Add(new ImportWarning(relative, path, "Not imported: an amendment must be a JSON object."));
                    index++;
                    continue;
                }

                Fields fields = new(relative, path, entry, fileWarnings);
                foreach (JsonProperty property in entry.EnumerateObject().Where(p => !AmendmentFields.Contains(p.Name, StringComparer.Ordinal)))
                {
                    fileWarnings.Add(new ImportWarning(relative, $"{path}.{property.Name}", "Not imported: the field is not part of the amendment format."));
                }

                if (!byReported && entry.TryGetProperty("by", out _))
                {
                    fileWarnings.Add(new ImportWarning(relative, $"{path}.by", "Not imported: who added an amendment (by); the publishing agent is the author on Quorix."));
                    byReported = true;
                }

                string? fiscalYear = entry.TryGetProperty("fy", out JsonElement fy) && fy.ValueKind is JsonValueKind.String or JsonValueKind.Number
                    ? (fy.ValueKind == JsonValueKind.String ? fy.GetString() : fy.GetRawText())
                    : null;
                string? field = fields.String("field");
                string? source = fields.String("source");
                DateOnly? date = fields.Date("date");
                bool hasValue = entry.TryGetProperty("value", out JsonElement value);
                decimal? number = fields.Number("value");
                if (fiscalYear is null || field is null || source is null || date is null || !hasValue || (value.ValueKind != JsonValueKind.Null && number is null))
                {
                    fileWarnings.Add(new ImportWarning(relative, path, "Not imported: an amendment needs fy, field, value (a number or null), source and date."));
                }
                else
                {
                    amendments.Add(new JournalAmendment(relative, index, ticker.Trim().ToUpperInvariant(), fiscalYear, field, number, source, date.Value, fields.String("note")));
                }

                index++;
            }

            warnings.AddRange(fileWarnings);
        }
    }

    /// <summary>Typed reads of one JSON object's fields; a value of the wrong type is reported and read as absent.</summary>
    private readonly struct Fields(string file, string path, JsonElement element, List<ImportWarning> warnings)
    {
        public string? String(string name)
        {
            if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.String && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text))
            {
                return text;
            }

            Report(name, "a non-empty string");
            return null;
        }

        public decimal? Number(string name)
        {
            if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number))
            {
                return number;
            }

            Report(name, "a number");
            return null;
        }

        public DateOnly? Date(string name)
        {
            string? text = String(name);
            if (text is null)
            {
                return null;
            }

            if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
            {
                return date;
            }

            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset instant))
            {
                return DateOnly.FromDateTime(instant.UtcDateTime);
            }

            Report(name, "a date (yyyy-mm-dd)");
            return null;
        }

        public ImmutableArray<string> Strings(string name)
        {
            if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            {
                return [];
            }

            if (value.ValueKind == JsonValueKind.Array && value.EnumerateArray().All(e => e.ValueKind == JsonValueKind.String))
            {
                return [.. value.EnumerateArray().Select(e => e.GetString()!).Where(s => !string.IsNullOrWhiteSpace(s))];
            }

            if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } single)
            {
                return [single];
            }

            Report(name, "an array of strings");
            return [];
        }

        private void Report(string name, string expected) =>
            warnings.Add(new ImportWarning(file, path.Length == 0 ? name : $"{path}.{name}", $"Not imported: the value must be {expected}."));
    }
}
