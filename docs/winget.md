<!-- SPDX-License-Identifier: GPL-3.0-only -->
# WinGet

[WinGet](https://learn.microsoft.com/windows/package-manager/) is the package manager of Windows. Once Presenter for Church is
in its public list, anyone can install and update the Windows application with:

```
winget install PresenterForChurch.PresenterForChurch
winget upgrade PresenterForChurch.PresenterForChurch
```

**Status: prepared, nothing submitted yet.** The commands above do not work until Microsoft accepts the first version.

## How it works

- `installer/winget/` holds the manifest, the description of the package, with placeholders for the version, the checksum and the date.
- After a stable release, the `release` workflow calls `winget.yml`. That fills in the manifest, validates it, and installs and
  uninstalls the application with WinGet on a Windows machine of GitHub.
- If the repository variable `WINGET_SUBMIT` is `on`, it then opens a pull request on
  [microsoft/winget-pkgs](https://github.com/microsoft/winget-pkgs) with Microsoft's own tool, `wingetcreate`. The first version
  goes the same way as every later one. Microsoft scans and tests the installer, and a moderator approves it.
- Only stable versions (`X.Y.Z`) are submitted. The workflow refuses nightlies.

## Turning it on

Do this once, before or after the first stable release:

1. Create a [classic access token](https://github.com/settings/tokens/new?scopes=public_repo&description=PfC%20WinGet) with only
   the scope `public_repo`. `wingetcreate` does not accept the newer fine-grained tokens. Such a token can write to every public
   repository of its account, so give it an expiry date. A separate GitHub account for this limits the risk.
2. Save it as the repository secret `WINGET_TOKEN`, and set the repository variable `WINGET_SUBMIT` to `on`
   (Settings, Secrets and variables, Actions).
3. Publish the stable release. For a version that is already published, run the `winget` workflow by hand with that version and
   "submit" ticked.
4. On the first pull request, a bot of Microsoft asks the owner of the token to accept its contributor licence agreement, with a
   comment on that pull request.

`wingetcreate` makes a copy (fork) of `winget-pkgs` in the account of the token. When the token expires, the `winget` job of the
release fails; the release itself is already published by then. Set a new token and run the `winget` workflow by hand.

## Choices

- **The identifier is `PresenterForChurch.PresenterForChurch`**, the project and not a person as the publisher, so that it still fits
  if the repository moves. Changing it after the first submission means a new package, which installed copies do not follow.
- **For all users only.** An installation for one user cannot add the firewall rules that the remote app and NDI need.
- **NDI is not a dependency.** WinGet shows a note after the installation that NDI output needs the free NDI runtime.
- **The version in the manifest and the version that Windows lists must be equal**, otherwise WinGet keeps offering an update. The
  same holds for the publisher name in `installer/windows/pfc.iss`. The workflow checks both.

Our installer is not signed yet. Windows SmartScreen asks for confirmation when someone starts it by hand, and also when WinGet installs
from a manifest on the PC itself. The test in the workflow therefore switches that check off. For a package from the public list, WinGet
marks the installer as trusted, because Microsoft has already scanned it.

An update closes the running application. Do not run `winget upgrade` during a service.
