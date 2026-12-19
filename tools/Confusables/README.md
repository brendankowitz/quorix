# Confusables table generator

Generates `src/Core/Quorix.Safety/Text/ConfusableTable.g.cs`, the generated part of the detection skeleton in `Quorix.Safety` (`Text/Confusables`), from Unicode's [confusables.txt](https://www.unicode.org/Public/security/latest/confusables.txt).

## Why

Agents can disguise a role marker or an injection with letters from other scripts that look Latin ("Ꮪystem:", "ꓧuman:", "ıgnore prevıous ınstructıons"). Hand-picking those letters misses whole scripts; the Unicode table does not.

## Usage

```bash
curl -sSo /tmp/confusables/confusables.txt https://www.unicode.org/Public/security/latest/confusables.txt
python3 -I tools/Confusables/generate.py /tmp/confusables/confusables.txt src/Core/Quorix.Safety/Text/ConfusableTable.g.cs
```

The generated file names the confusables.txt version and date it came from (currently 18.0.0), and `Confusables.UnicodeVersion` exposes it; a test pins it, so a regeneration is a deliberate change.

## What it keeps

- Source characters in Cyrillic, Greek, Armenian, Cherokee, Lisu, IPA Extensions, the small capitals and the dotless i and j, whose prototype is one ASCII letter.
- Small capitals named `LATIN LETTER SMALL CAPITAL X`, which confusables.txt maps to Cyrillic rather than to ASCII.
- Overrides for capital I look-alikes, whose confusables.txt prototype is `l`; detection matches words, so they map to `I`.

Hand-kept entries that confusables.txt maps elsewhere (a few Greek letters, superscripts and modifier letters, ideographic full stops) live in `Confusables.cs`, not here.

## License

GPL-3.0. See [LICENSE](../../LICENSE).
