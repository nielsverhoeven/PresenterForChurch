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
- Idempotency of request ids belongs to the server, not here. `expectedSeq` conflicts are decided here.
- Behaviour decisions (navigation clears Blank and Logo, Clear All, stop-at-end) are documented on `ShowController` and covered by tests.

Test: `dotnet test tests/Pfc.Show.Tests`
