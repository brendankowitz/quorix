# Quorix.FinancialSkills.Importer

A command-line tool (`quorix-import`) that maps a [financial-skills](https://github.com/brendankowitz/financial-skills) `value-journal` workspace onto Quorix objects, so an existing journal can be the first source of content.

**Status:** Placeholder that prints a message and exits with code 1.

## Why

- Predictions, claims, kill criteria, retrospectives, learnings and amendments map almost field for field.
- Local adopted learnings re-enter as hypotheses, because community adoption counts independent owners.

## Key types

| Type or member | Purpose |
| --- | --- |
| Mapping | `predictions/*.json` to theses with claims, `retros/*.md` to retrospectives, `learnings.md` to learnings, `*.amendments.json` to evidence, `NO-ACTION` screener rejections to theses with action `NO-ACTION`. Planned. |

## Dependencies

`Quorix.Domain`.

## License

GPL-3.0. See [LICENSE](../../LICENSE).
