<!-- SPDX-License-Identifier: GPL-3.0-only -->
# Code signing policy

**Status: the Windows files are not signed yet.** The project is applying to the SignPath Foundation. The rules below hold from the first
signed release onwards.

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).
Windows will therefore show *SignPath Foundation* as the publisher.

## Roles

| Role | Who | Task |
|---|---|---|
| Committers and reviewers | [nielsverhoeven](https://github.com/nielsverhoeven) | Every change to `main` goes through a pull request; a change by anyone else is reviewed before it is merged |
| Approvers | [nielsverhoeven](https://github.com/nielsverhoeven) | Approves every signing request by hand, one per release |

Everyone in these roles must use multi-factor authentication on GitHub and SignPath.

## What is signed

- Only files that the `release` workflow of this repository built on GitHub Actions from a commit on `main`.
- The installer (`pfc-<version>-windows-x64-setup.exe`) and the programs and libraries of PfC itself (`pfc-*.exe`, `Pfc.*.exe`,
  `pfc-*.dll`, `Pfc.*.dll`). They all carry the product name *Presenter for Church* and the version of the release.
- Libraries of other projects are included as their makers published them and do not get the signature of PfC. `NOTICE` lists them.
- The NDI runtime is not included and not signed.

## Privacy and changes to the computer

- [Privacy policy](privacy.md): there is no telemetry, and the project receives no data from the application.
- The installer adds rules to Windows Firewall only when that task is ticked, and the uninstaller removes them.

## Reporting a problem

Report a suspicious signed file as described in [`SECURITY.md`](../SECURITY.md), or to the SignPath Foundation at
support@signpath.io.
