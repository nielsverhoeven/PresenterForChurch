# B11 — Installer, signing and updates

| | |
|---|---|
| Phase | 3.7 |
| Requirements | — |
| Depends on | B04–B09 |
| Design | target architecture §8 |

## Goal
PfC installs and updates on the production PC without manual work, and never during a service.

## Scope
- In: Velopack installer for Windows; NDI runtime check; firewall rule for the remote port, created by an
  elevated helper (Velopack installs per-user without elevation); updates only at the administrator's request, never
  automatic during use; signing (BP39); macOS and Linux packages for smoke tests.
- Out: automatic updates without confirmation. Velopack has no built-in rollback; rollback is a reinstall of the
  previous version.

## Acceptance criteria
- [ ] AC1 Clean install on a test machine through to working NDI sources, with no manual steps except the NDI runtime.
- [ ] AC2 Update works; reinstalling the previous version keeps all data (rollback).
- [ ] AC3 After a clean install the remote is reachable on the chosen NIC, with its network profile checked.

## Review by Niels
Install on the production PC (outside service times).
