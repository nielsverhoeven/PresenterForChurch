<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Domain

Purpose: the domain model and the pure slide generation. Song, Bible (books, `BibleReference` parser for Dutch and English),
Theme, Service and service items, `SlideGenerator` (song/passage/text/image + theme → slides), `ServiceCompiler`
(service + `IServiceContent` → `CompiledService`, the snapshot `Pfc.Show` works on).

Boundaries
- No dependencies beyond the BCL; no I/O, no clocks, no static mutable state. Everything is a pure function or an immutable record.
- Does not know storage, UI, the engine or the wire format.
- Records here are persisted as JSON by `Pfc.Storage` (System.Text.Json); renaming a property is a storage migration.
- No real lyrics or licensed Bible text in tests: invented placeholder text only.

Test: `dotnet test tests/Pfc.Domain.Tests`
