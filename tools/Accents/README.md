# Accent table generator

Generates `src/Application/Quorix.Application/Search/AccentTable.g.cs`: the Latin, Greek and Cyrillic letters with an accent built in (lower case, or without one), by their plain letter. Keyword search uses it to drop accents.

## Why

`é` can be one character or an `e` followed by a combining accent, and both look the same. The repository builds with `InvariantGlobalization`, where `string.Normalize` does nothing, so the pairs have to come from a table.

## Usage

```bash
python3 -I tools/Accents/generate.py src/Application/Quorix.Application/Search/AccentTable.g.cs
```

The generated file names the Unicode version of the Python that ran it. A change to the table changes the word rules: raise `SearchWords.RulesVersion` and run `search-index-rebuild`.

## License

GPL-3.0. See [LICENSE](../../LICENSE).
