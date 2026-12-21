# Starting with Presenter for Church on another device

*For Niels (and Claude) to pick up the project on a new laptop. Updated 04-11-2026.*

Everything the project is lives in this public repository (GitHub, `PresenterForChurch`). Claude Code's automatic memory does **not**
come along; what was in it is now in `CLAUDE.md`.

## 1. Accounts and synchronisation

- A GitHub account with write access to the `PresenterForChurch` repository.
- Claude account with Claude Code (desktop app or CLI).
- Device-specific setup (local paths, synchronised folders, extra working folders, memory) lives in a local,
  untracked file `CLAUDE.local.md`; it is never committed.

## 2. Software

With `winget` in an administrator terminal (check an id with `winget search <name>` if it is not found):

```powershell
winget install Git.Git GitHub.cli Microsoft.PowerShell Microsoft.DotNet.SDK.10 Rustlang.Rustup
```

```powershell
winget install Google.Protobuf
```

```powershell
winget install Microsoft.VisualStudio.2022.BuildTools --override "--wait --passive --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended"
```

Wait until the Build Tools window closes. Claude Code (native installer, no administrator rights needed):

```powershell
irm https://claude.ai/install.ps1 | iex
```

Then close the administrator terminal and open a **new, ordinary** terminal: winget and the installer only update
`PATH` for new windows. In it run: `rustup default stable` and
`cargo install cargo-deny cargo-audit` (`cargo-nextest` as test runner is our own choice, not from the
target architecture; Miri and `cargo-fuzz` only come with the quality harness). All following steps are done
in such an ordinary terminal. Docker Desktop is optional (only needed for the Docker devbox from
`analysis/development-environment.md`).

What was on the first laptop (04-11-2026): .NET SDK 10.0.401, Git 2.55, gh 2.102, PowerShell 7.6, Node 22,
Docker 29, Claude Code 2.1.x. Rust, protoc and cmake were **not** there; they
are only needed from phase 0.

Not needed on the new device: the legacy presentation system (the import is tested against the encrypted copy
of its real data folder, see §5).

## 3. Cloning repositories

```powershell
gh auth login
```

```powershell
gh repo clone <owner>/PresenterForChurch <repos-root>\PresenterForChurch
```

The `PresenterForChurch` clone is all that is needed; documents and code live in this one repository.

After cloning, check that `START-HERE.md`, `CLAUDE.md` and `analysis/development-environment.md` are present;
if they are missing, the handover from the previous laptop was not pushed. If the path `<repos-root>`
changes, adjust `CLAUDE.local.md`.

## 4. Starting Claude Code

1. Open Claude Code in `<repos-root>\PresenterForChurch`.
2. Put device-specific paths and extra working folders in the local, untracked `CLAUDE.local.md`.
3. First message, for example:

   > Read START-HERE.md, CLAUDE.md, decisions.md and plan/plan-v0.3.md. I am working on a new laptop. Briefly summarise
   > where the project stands and start with phase 0, step 0.1.

Claude then reads `CLAUDE.md` (rules, working model, where things are), does `git pull`, and ends the session with
commit and push plus the logbook.

Step 0.1 sets up the code structure inside this repository (no separate code repository; D10). Claude first puts
the layout to Niels for confirmation.

## 5. What Niels supplies himself for phase 0

1. A copy of the real data folder of the legacy presentation system (without its user database), **encrypted and outside any synchronised folder and
   outside every repo**, for example in a VeraCrypt or BitLocker container on the laptop. Tell Claude the path
   in the conversation, not in a file.
2. The choice of production PC: GPU make and model, Windows build.
3. The inventory of current usage with the team (step 0.4 in the plan).
4. The licence applications for NBV21, HSV, English translation and the questions to CCLI (step 0.5); Claude writes the texts.
5. Later: download the NDI SDK and accept the EULA (never goes into a repo).

## 6. Checking that everything works

```powershell
git -C <repos-root>\PresenterForChurch log --oneline -1
```

```powershell
dotnet --version; cargo --version; gh auth status; claude --version
```

## 7. At the end of every session

`git push` to `origin main` and `logbook.md` updated. That way the next session can continue on whatever device.
