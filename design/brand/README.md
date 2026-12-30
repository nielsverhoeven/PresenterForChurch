<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Logo

A window of slides: every pane is a slide, and the light panes form a cross. Original artwork (decision D14).

| File | Use |
|---|---|
| `icon.svg` | App icon from 40 px up |
| `icon-small.svg` | App icon up to 32 px: larger and drawn on a 16 px grid, so it stays sharp |
| `mark-on-dark.svg`, `mark-on-light.svg` | The mark without a tile |
| `mark-black.svg`, `mark-white.svg` | One colour |

Colours: tile `#16181D`; light panes `#FFE3A1` and `#FFFFFF`; glass `#2A6FDB`, `#1C4FA8`, `#D3323A`, `#B0232C`.
On a light ground the light panes are `#F2B632` and `#F9D886`.

Derived files, to update together with the masters. `make-windows-images.py` makes the first two:

- `src/dotnet/Pfc.Desktop/Assets/pfc.ico`: 16 to 32 px from `icon-small.svg`, 40 to 256 px from `icon.svg`. Used for
  the Windows executable, the app windows and the installer. Up to 128 px the images are bitmaps, not PNG: Windows
  does not show small PNG images everywhere.
- `installer/windows/images/`: the logo in the windows of the installer, in sizes for each display scaling.
- `src/mobile/Pfc.Remote/Resources/AppIcon/` and `Splash/`: the same drawing as `icon.svg`, split into background and
  foreground. The build makes all Android and iOS sizes from it.
