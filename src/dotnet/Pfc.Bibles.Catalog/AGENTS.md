<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Bibles.Catalog

Purpose: everything about freely usable Bible translations that the desktop application and the central server must do in
the same way. Depends on `Pfc.Domain` only; no storage, no user interface. Namespace `Pfc.Bibles`.

- `BibleCatalog` / `catalog.json` (embedded): id, name, language, scope, licence, attribution, note, format, URL, size, SHA-256.
- `EbibleCatalog`: the second, live catalogue, made from the CSV list of eBible.org (`FetchAsync`, `Parse`). `EbibleArchive`:
  unpacks and checks one of its zip files. Such an entry has no `Sha256` and no size.
- `BibleFileFetcher`: downloads and checks the file of an entry, hands it to the caller and removes it.
- `BibleFileReader`: streaming OSIS (verse containers and milestones) and USFX readers → `BibleVerse` sequence.
- `ZefaniaWriter`: the verses as Zefania XML, the format of the central server. The same verses give the same bytes.

Callers: `Pfc.Bibles` (library of the application), `Pfc.Central.Services.BibleDownloadService` (central library).

Boundaries
- **Licence rule:** an entry is only added when its text is in the public domain or under CC0, CC BY or CC BY-SA, and the
  licence is recorded in the entry. Nothing with a licence key, a purchase, or non-commercial / no-derivatives terms.
  `BibleCatalog.Parse` enforces the list of accepted licences; Creative Commons entries must carry the attribution line and the
  licence URL, and both are stored in the translation's licence note. The table for people is `docs/bible-downloads.md`:
  keep it in step with `catalog.json`.
- **No Bible text in this repository** (not even public-domain text): the catalogue holds links and checksums only, and the
  tests use invented text.
- eBible.org makes its files again every few weeks, so nothing can be pinned. The list gives the licence without a version;
  the file must state the same licence (`copr.htm`; Creative Commons with version 4.0, public domain without words that contradict it) and hold the SHA-256 of the text
  (`signature.txt.asc`), else it is refused. In December 2026 this held for all 150 archives that were tried. The checksum is
  from the same server: it finds damage, not a hacked site. A public-domain claim there is for the United States:
  `EbibleCatalog.Withheld` names the texts that are known to be protected in the European Union.
- Esther and Daniel are taken from the Greek form (`ESG`, `DAG`) when the file has no other one before it; the two forms are never mixed.
- Downloads of the built-in catalogue: HTTPS only, URLs on hosts from `BibleCatalog.AllowedHosts` only (a redirect to another host is refused), every URL pinned to a revision, and the file must have
  exactly the recorded size and SHA-256 before it is parsed. XML is read with DTD processing off and no resolver.
- Only the 66 books in `Pfc.Domain.BibleBooks` are stored; other books in a file are skipped. Footnotes, cross-references,
  headings and introductions are left out. A verse range ("9-10") is stored under its first number.
- `Pfc.Central/Dockerfile` copies this project by name; a new dependency of this project must be added there too.

Updating the catalogue: pin the new revision of the source in every URL, recompute `bytes` and `sha256` for each file
(`sha256sum`), re-read the licence statement of every entry at that revision, set `licencesCheckedOn`, and run
`pfc-bibles install --all` against a scratch library to see every file convert.

Test: `dotnet test tests/Pfc.Bibles.Tests`.
