<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Golden frames

Reference images of the render engine (`src/native/crates/pfc-render/tests/golden.rs`).

- `NAME.PROFILE.scene.json` is a scene in proto3 JSON; `PROFILE` is `audience`, `stream` or `stage`.
- `NAME.PROFILE.png` is the expected result at 640x360, rendered with the bundled font only (Inter, OFL-1.1).
- Stage scenes are rendered with the wall clock fixed at 1700000000000 ms (UTC offset 0).
- A pixel counts as different when a channel differs by more than 8; up to 0.05 % of the pixels may differ.
- All text is invented placeholder text. Never put real lyrics or licensed Bible text here.

Regenerate after an intended change, then review the images by eye:

    PFC_UPDATE_GOLDEN=1 cargo test -p pfc-render --test golden

The same scene can be rendered by hand: `pfc-engine render --scene x.scene.json --profile audience --size 640x360 --out x.png`.

`@GOLDEN@` inside a scene file is replaced with the absolute path of this folder (used for `logo-mark.png`, a
synthetic test logo). The `logo` scenes show the Logo screen: on Audience the background colour with the centred logo,
on Stream a fully transparent frame.
