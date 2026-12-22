<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Show

Purpose: the single source of truth for what is live (G-6). `ShowController.Execute(ShowCommand, CommandOrigin) → CommandResult` is
the one entry point for the operator UI, the remote server and the REST API. State is an immutable `ShowState` with a monotonic
`Seq`; `SceneBuilder` turns it into a plain `SceneModel` for the engine mapper.

Boundaries
- Depends on `Pfc.Domain` only. No I/O, no storage, no protobuf, no UI. Storage reaches it through `CompiledService` snapshots and
  the `IShowUsageSink` hook (called from a background thread).
- `Execute` is synchronous, takes one lock, costs microseconds, and never calls out while holding the lock; `StateChanged` is raised
  after the lock is released, in order, on the issuing thread (handlers must be fast and must not block).
- Editing the service (`ServiceUpdate`) or loading another one never changes what is live.
- Coming back to a service that was left carries on where it was (as long as nothing went live from another service); when the item
  that was reached is gone by then, "next" is the first item that came after it and still exists (the end when it was the last one).
  An item that was removed and put back (Undo) carries on inside it.
- Outputs can show different lines of a song (`Slide.Views`). `Next` is always the next click; `StageNext` is what follows the block that
  the stage shows. When the live song is divided differently, the place is worked out from the slide that really went live
  (`PlaceCursor`): "next" shows every line after it, and repeats lines rather than skipping one.
- Idempotency of request ids belongs to the server, not here. `expectedSeq` conflicts are decided here.
- Behaviour decisions (navigation clears Blank and Logo, Clear All, stop-at-end) are documented on `ShowController` and covered by tests.

Test: `dotnet test tests/Pfc.Show.Tests`
- **Live theme snapshot:** going live (or Take) resolves the item's theme once (`ShowOptions.ThemeResolver`) into
  `ShowState.LiveTheme`/`LiveThemeId`. Editing or deleting a theme never changes what is live; Clear Slide (F3) keeps the
  snapshot (the background stays), Clear All (F4) drops it. `SceneBuilder` uses the snapshot, not a lookup by id.
- Section jumps (1–9, R, B) act on the item selected in the grid (`SelectedItemId`), and put it live.
