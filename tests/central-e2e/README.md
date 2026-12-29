<!-- SPDX-License-Identifier: GPL-3.0-only -->
# End-to-end tests of PfC Central

Playwright tests of the web pages and the sync API (`design/08-central-server.md`). Node 22.

```
npm ci
npx playwright install chromium     # once
./run-local.sh                      # builds the server, starts it on port 5290, tests it, stops it
npm run report                      # open the HTML report
```

`run-local.sh` passes its arguments to `playwright test`; `PFC_DOTNET_ARGS` goes to `dotnet publish` (for example
`--artifacts-path /tmp/artifacts`). Against a server that already runs, use `npx playwright test` with these variables:

| Variable | Default | Meaning |
|---|---|---|
| `PFC_E2E_BASE_URL` | `http://127.0.0.1:5290` | The server |
| `PFC_E2E_ADMIN_EMAIL`, `PFC_E2E_ADMIN_PASSWORD` | required | A local administrator of it |
| `PFC_E2E_EVIDENCE_DIR` | `evidence` | Screenshots (`NN-what.png`) and `junit.xml` |
| `PFC_E2E_SSO_USER`, `PFC_E2E_SSO_PASSWORD`, `PFC_E2E_SSO_KIND` | off | Also sign in through the provider (`authentik`) |
| `PFC_E2E_DOWNLOADS` | off | `1`: also download three real free translations, and delete them again (needs the internet; only on a server that does not have them) |
| `PFC_E2E_RUN_ID` | made per run | The id in the names of what a run creates |

## What is where

| File | Covers |
|---|---|
| `tests/00-setup.ts` | The Blazor script is served; the administrator signs in once |
| `tests/01-auth.spec.ts` | Sign-in and out, redirects, security headers, health, API without a token |
| `tests/02-songs.spec.ts` … `05-services.spec.ts` | Songs, the import of a SongSelect download (invented text), Bibles, media (also by dropping files, `support/drop.ts`) and themes, services |
| `tests/02-songs.spec.ts` … `05-services.spec.ts` | Songs, the import of a SongSelect download (invented text), Bibles and the page that downloads them, media and themes, services |
| `tests/06-roles.spec.ts` | What each role may and may not do |
| `tests/07-devices-sync-api.spec.ts` | Enrolment, the sync API, revocation, the activity log |
| `tests/08-language.spec.ts` | The preferred language of the church (put back afterwards) and the own choice of a person |
| `tests/08-sso.spec.ts` | Optional sign-in through the identity provider |
| `tests/09-cleanup.spec.ts` | Removes what the run made; runs after the others, also when they failed |

One worker, in this order.

## On a server that is in use

- Everything created starts with `E2E <run id>` (accounts: `e2e-<run id>-...@e2e.example.org`). Only such things are
  changed or deleted. While the run lasts they are visible to people and, like any library item, go to computers that
  synchronise then; do not run it during a service.
- The test device stays in the list as revoked (devices cannot be deleted), the activity log keeps the actions, and the
  account made for a provider sign-in stays.
- The administrator's session is kept in `.auth/` (not in git). Screenshots black out table rows and tiles of others,
  but look at them before passing them on. Traces of failed tests hold passwords and cookies.
- The server takes 10 sign-in posts a minute per address; the suite waits a minute when it reaches that.
- A run that was interrupted is cleaned up with its id (printed at the start):
  `PFC_E2E_RUN_ID=<id> npx playwright test --project=setup` (the clean-up follows the setup).
