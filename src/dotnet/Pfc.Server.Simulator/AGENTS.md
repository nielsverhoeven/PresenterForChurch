<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Pfc.Server.Simulator

Runs the real `Pfc.Server` against the built-in demo service (invented placeholder content) with an in-memory device store and no
engine. The remote app (B10) is developed and tested against it.

    dotnet run --project src/dotnet/Pfc.Server.Simulator -- --bind <lan-ip> --port 47800 --pair-code 123456 --print-qr [--mdns] [--role operator]

`--pair-code` is simulator-only: the code never expires and can be reused. Without it a fresh code is opened every two minutes.
Commands, state changes and connections are logged to the console. State is lost on exit; the certificate lives in the temp folder
(`--data-dir` to change), so phones stay paired in terms of pinning but must pair again after a restart (devices are in memory).
