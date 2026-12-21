<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Bibles

Purpose: let an operator get Bible translations without hunting for files: a catalogue of translations that may be
downloaded and used freely, a downloader that checks every file, and readers that convert OSIS and USFX into the PfC
Bible store (Zefania goes through `BibleRepository.ImportZefaniaAsync`). Library plus console tool `pfc-bibles`.

    pfc-bibles list [--language <code>] [--library <file.db>]
    pfc-bibles install <id>... --library <file.db>
    pfc-bibles install --all [--language <code>] --library <file.db> [--force]

- `BibleCatalog` / `catalog.json` (embedded): id, name, language, scope, licence, attribution, note, format, URL, size, SHA-256.
- `BibleDownloader`: `GetStatusAsync` (catalogue + what is installed), `InstallAsync`, `InstallManyAsync`, with
  `IProgress<BibleInstallProgress>` and cancellation. This is the API for the user interface.
- `BibleFileReader`: streaming OSIS (verse containers and milestones) and USFX readers → `BibleVerse` sequence.

Boundaries
- **Licence rule:** an entry is only added when its text is in the public domain or under CC0, CC BY or CC BY-SA, and the
  licence is recorded in the entry. Nothing with a licence key, a purchase, or non-commercial / no-derivatives terms.
  `BibleCatalog.Parse` enforces the list of accepted licences; Creative Commons entries must carry the attribution line and the
  licence URL, and both are stored in the translation's licence note. The table for people is `docs/bible-downloads.md`:
  keep it in step with `catalog.json`.
- **No Bible text in this repository** (not even public-domain text): the catalogue holds links and checksums only, and the
  tests use invented text.
- Downloads: HTTPS only, catalogue URLs on hosts from `BibleCatalog.AllowedHosts` only (a redirect to another host is refused), every URL pinned to a revision, and the file must have
  exactly the recorded size and SHA-256 before it is parsed. XML is read with DTD processing off and no resolver.
- A failed or cancelled install changes nothing in the library (one transaction; the download goes to a temporary file).
- Only the 66 books in `Pfc.Domain.BibleBooks` are stored; other books in a file are skipped. Footnotes, cross-references,
  headings and introductions are left out. A verse range ("9-10") is stored under its first number.
- Never call the downloader from the cue path; it is network and disk work.
- Depends on `Pfc.Domain` and `Pfc.Storage` only.

Updating the catalogue: pin the new revision of the source in every URL, recompute `bytes` and `sha256` for each file
(`sha256sum`), re-read the licence statement of every entry at that revision, set `licencesCheckedOn`, and run
`pfc-bibles install --all` against a scratch library to see every file convert.

Test: `dotnet test tests/Pfc.Bibles.Tests` (no network: a fake HTTP handler serves synthetic files).
