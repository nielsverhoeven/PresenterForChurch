<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Bibles

Purpose: install translations of the catalogue (`Pfc.Bibles.Catalog`) in the library of the application. Library plus
console tool `pfc-bibles`.

    pfc-bibles list [--source ebible] [--language <code>] [--library <file.db>]
    pfc-bibles install <id>... [--source ebible] --library <file.db>
    pfc-bibles install --all [--language <code>] --library <file.db> [--force]

- `BibleDownloader`: `GetStatusAsync` (catalogue + what is installed), `InstallAsync`, `InstallManyAsync`, with
  `IProgress<BibleInstallProgress>` and cancellation. This is the API for the desktop user interface.

Boundaries
- Catalogue, licence rule, download, checks and file readers belong in `Pfc.Bibles.Catalog`, which the central server
  uses too. Only what touches `Pfc.Storage` is here.
- A failed or cancelled install changes nothing in the library (one transaction; the download goes to a temporary file).
- Never call the downloader from the cue path; it is network and disk work.

Test: `dotnet test tests/Pfc.Bibles.Tests` (both projects; no network: a fake HTTP handler serves synthetic files).
