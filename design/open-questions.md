# Open questions

What Niels still has to decide or deliver. Once decided: move to `README.md` (§Design decisions) and `decisions.md`.

| # | Question | Advice | Affects |
|---|---|---|---|
| V-REM-3 | App Store distribution of the GPL-licensed `Pfc.Remote`: needs a contribution agreement (CLA) for outside contributors, and the copyright question for AI-written code | Decide before the first App Store release; TestFlight is fine meanwhile | B10 |
| V-REM-5 | Replace the typed-code proof with a PAKE (e.g. SPAKE2 / OPAQUE-style) so that a LAN attacker who records `pair/start` cannot guess the 6-digit code offline; today this is mitigated by the check code (SAS, commit-reveal), per-address limits, the operator's approval and single use, not eliminated (see `design/04-remote-control.md` §Pairing). A .NET PAKE library of acceptable quality and licence is needed on both server and phone | Not needed for v0.1 as long as the operator always confirms the check code; decide with the first release outside the own network | B09, B10 |
| V-REM-4 | Who uses the remote (minister, reader, band, second operator) and how many devices at once? | Design assumes ≤ 5 | B09, B10 |
| V-NDI-2 | Which streaming software runs on the stream PC, and does it read NDI with alpha? | Verify before B05 AC7 | B05 |
| V-NDI-3 | Should the stage go via NDI, via HDMI or both? | Support both; NDI by default | B05 |
| V-NDI-4 | Is UYVA alpha premultiplied or straight in the NDI SDK? | S1 sends **straight, full range** (the SDK documents BGRA as not premultiplied; `schema/shm/v1.md` §4). Confirmed in NDI Studio Monitor on 2026-12-21; still to check in the streaming software (step 7) before B05 AC7 | B05 |
| V-NDI-5 | Does Bitfocus Companion's Generic HTTP module accept a self-signed certificate? | If not: separate token-protected HTTP listener restricted to the Companion host | B09 |
| V-UI-1 | Should "next" after the last slide automatically go to the next item? (Open question; `02-operator-ui.md` shows it as a proposal.) | Yes, with a setting to stop | B08 |
| V-NET-1 | Which network card does the remote server bind to (Wi-Fi/LAN vs AV network), and what Windows network profile does it have? Deviates from BP36 (loopback only) | Bind to one configurable NIC, default the LAN/Wi-Fi card, never "all"; check and show the network profile at setup | B09, B10 |
| V-PC-1 | Production PC: GPU brand, Windows build, number of NICs | Needed for B03–B06 | B03–B06 |
| V-PERF-1 | A fixed test PC as self-hosted runner for performance gates (never the production PC) | Provide one; until then performance ACs are manual measurements | B03–B06, `06-quality.md` |
| V-CODE-1 | Recommendations from the code analysis (other thread) | Process into `06-quality.md` as soon as they arrive | 05, 06 |
