# Licence texts

The texts of the allowed licences (MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause, 0BSD), from the SPDX
License List data (`text/<id>.txt` in [spdx/license-list-data](https://github.com/spdx/license-list-data), CC0-1.0).
`tools/third-party-notices.py` uses them for a NuGet package that ships no licence file of its own: the text goes into
`src/NewDay.Server/THIRD-PARTY-LICENSES.txt` with the copyright or author information from the package metadata.

Changed from SPDX: the placeholder copyright line at the top (`Copyright (c) <year> <copyright holders>` and the like)
is removed; trailing spaces are removed.
The appendix of Apache-2.0 keeps its `Copyright [yyyy] [name of copyright owner]`: it is part of the licence's
instructions, not a notice. `web/scripts/third-party-licenses.mjs` repeats `MIT.txt`, because the web image's build
context does not include `tools/`; keep the two the same.

There is no PostgreSQL text: that licence names its holder in the disclaimer, so a package under it needs its own
text in `packages/`, and the tool stops without one.

## `packages/`

Texts of single packages, taken from the package's upstream repository at the tag of the shipped version, with line
ends and trailing spaces normalised:

- `<package>.txt` is the package's own licence file, used instead of the SPDX text when the package ships none. It is
  there for the PostgreSQL licence (Npgsql, which names Npgsql in the disclaimer) and for BSD-3-Clause, whose third
  clause names the holder.
- `<package>.NOTICE.txt` is the NOTICE file of an Apache-2.0 project whose package does not ship it, kept to be safe.

When such a package is updated, take the files again from the new version's tag.
