<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Sync.Cli

Purpose: console tool `pfc-sync`, which connects a library to PfC Central and synchronises it without the desktop
application (servers, scripted tests, first set-up).

    pfc-sync status     --library <file.db>
    pfc-sync connect    --library <file.db> --server <https url> [--code <enrolment code>] [--name <device name>] [--create]
    pfc-sync sync       --library <file.db> [--push | --no-push] [--json]
    pfc-sync disconnect --library <file.db>

Boundaries
- A thin shell over `Pfc.Sync`: no sync logic here.
- The token and the enrolment code are never printed or logged; usage errors never repeat an argument value.
- `--library` comes from the option or `PFC_LIBRARY`; there is no per-user default.
- Results go to standard output, progress, prompts and failures to standard error. Exit codes: 0 done, 2 sync completed
  with skipped items or conflicts, 1 failed or wrong usage.

Test: `dotnet test tests/Pfc.Sync.Tests` (`CliTests.cs`).
