# AGENTS.md — VoiceDictation

> **This file is the canonical instruction set for AI assistants working on this project.**
> Read it in full before making any changes. Where anything else in this repo disagrees
> with this file, **this file wins** — see §7 for documents that are deliberately stale.
>
> For the detailed engineering history (root causes, verification techniques, bugs that
> were invisible from reading the code), see `HANDOVER.md` — especially §9 and §12.

---

## 1. What this is

A Windows system-tray app: C# / .NET 8. The tray, hotkeys, audio capture and the
dictation overlay are Windows Forms; the Settings and Guide windows are WPF (§10).

Press **Win+\\** or click the tray icon, speak, and the app transcribes via Groq Whisper,
cleans the text up via a Groq chat model, and pastes the result at the cursor.

| | |
|---|---|
| Repo | `github.com/granterogers/voice-dictation` — **PUBLIC** |
| Working copy | `C:\Users\grant.rogers\My Apps\DEV\voice-dictation` |
| Source | `voice-dictation-program.cs`, `voice-dictation.csproj` |
| Build output | `bin\Release\net8.0-windows\win-x64\publish\VoiceDictation.exe` |
| Stack | .NET 8 / WinForms + WPF / NAudio 2.2.1 / WPF-UI 4.3.0 / Groq API |

---

## 2. Workflow

**Git is the workflow.** Edit the source in the working copy, build, test, commit, push.
There is no deploy script, no base64 bundling, and no GitHub Contents API — see §7.

1. Edit `voice-dictation-program.cs` directly.
2. Build and relaunch (§3). The user tests the running app.
3. `git add` / `git commit` / `git push origin main` once the user asks you to.
4. **Rebuild and relaunch again after pushing** — see §4.

### Rules

- **Push whenever the work is ready - do not ask.** Standing permission, given
  2026-12-14, replacing the earlier "only when the user asks" rule. Build, run the
  tests, relaunch the app, then commit and push. Verify the tag landed (section 4) and
  rebuild afterwards so the running app does not lag it.
  This covers this repo's `main` only. It is not permission for anything else
  outward-facing, nor for pushing work that is untested or that the user has
  explicitly asked to review first.
- Work on `main`. That is what this repo does; do not open branches or PRs unprompted.
- **Prefer the PowerShell tool for `git push`.** The Bash tool's `git push` has returned a
  silent exit 128 in this environment, repeatedly, for reasons never diagnosed.
- PowerShell cannot pipe a heredoc into `git commit -F -`. Write a long commit message to
  a file in the scratchpad and pass the path.

---

## 3. Build and run

```powershell
# Kill the running instance first: the single-instance mutex makes a second copy exit
# silently, and the running exe locks the file that publish needs to overwrite.
Get-Process -Name VoiceDictation -ErrorAction SilentlyContinue |
  Stop-Process -Force -ErrorAction SilentlyContinue

dotnet publish "voice-dictation.csproj" -c Release -r win-x64 `
  --source "https://api.nuget.org/v3/index.json" `
  --source "C:\Users\grant.rogers\.nuget\packages"

Start-Process "bin\Release\net8.0-windows\win-x64\publish\VoiceDictation.exe"
```

**The `--source` flags are mandatory.** `NuGet.config` pins package sources to the local
cache only, which the user has chosen to keep. Without the flags the restore fails with
`NU1102` whenever the SDK wants a runtime pack newer than the cache holds. Do not "fix"
this by deleting `NuGet.config` — that decision has been made.

A full publish is slow (~2-5 min, self-contained single file ~155 MB). Give the tool a
generous timeout. The build ends with `Build version: vX.Y.Z`.

**Kill and relaunch without asking.** This is a standing instruction from the user.

**The app is INSTALLED on this machine (since 2026-12-31), so relaunch through
`install.ps1`, not from `publish\`.** Running the publish copy directly no longer
works the way it reads: the installed copy under `%LOCALAPPDATA%\Programs\
VoiceDictation` owns the single-instance mutex, so a freshly built publish exe
**exits silently** and the user keeps running the OLD build with no error anywhere.
Nothing in the build output reveals this. Finish a build with:

```powershell
.\install.ps1 -Silent        # stops the running copy, upgrades it, relaunches it
```

It preserves `settings.json`, `groq_key.txt` and the log, and skips the 606MB
`models\` copy when the target already has them, so an upgrade is quick.

---

## 4. Versioning

Versions are tagged by a **global `PostToolUse` hook** at
`~/.claude/hooks/version-on-push.ps1`, outside this repo. The first push to a repo
creates `v1.0.0`; every push after bumps the **minor** version (`v1.1.0`, `v1.2.0`, …).

- **Never create, bump or push a tag by hand** — that double-tags the repo.
- If the hook's `Successful push to version vX.Y.Z` confirmation does not appear, verify
  with `git tag --points-at HEAD` and `git ls-remote --tags origin refs/tags/<tag>`.
  Note `ls-remote` sorts **lexically**, so `v1.9.0` sorts after `v1.47.0` — querying the
  specific ref is the only reliable check.
- `voice-dictation.csproj` reads the tag at build time into `InformationalVersion`, so a
  build made *before* pushing bakes in the *previous* tag. **Always rebuild and relaunch
  immediately after a push** so the running app's version never lags the tag.

---

## 5. Credentials and secrets

**This repository is public.** Treat everything committed as published forever.

- **Never put a credential in any file in the repo** — not a token, not a key, not as a
  placeholder that later gets substituted, not inside a generated script. A GitHub token
  reached this public repo exactly that way once already (§7).
- The Groq key lives in `groq_key.txt` next to the exe (inside the ignored `bin/` tree).
  Never print it, log it, or commit it. Assume it is already there; do not ask.
- The trace log (§6) deliberately records transcript text but never the key. Keep it that
  way when adding log lines.

### Never commit

| Path | Why |
|---|---|
| `bin/`, `obj/` | Build output |
| `groq_key.txt` | Live credential |
| `voice-dictation.log` | Local trace, contains dictated text |
| `sounds/` | **Anthropic-owned audio** extracted from the installed Claude desktop app for local use. Redistributing it from a public repo is not ours to do. |

All four are in `.gitignore`. `AppSettings.ResolveSound()` falls back to an all-Windows
scheme when `sounds/` is absent, so a fresh clone works without it.

---

## 6. Debugging: read the log first

`voice-dictation.log`, next to the exe, records each cycle: `=== CYCLE START/END ===`,
every sound with the line number that triggered it, the capture mode, and
`RAW` → `POLISHED` → `FORMATTED` as JSON-escaped strings.

This log is the single highest-value debugging tool in the project. It has already
converted two separate "mystery sound" reports into a one-line root cause. **Reach for it
before theorising.**

Two classes of bug in this codebase are invisible from reading the source:

- **Silently swallowed exceptions.** `Polish()` degrades to raw transcript text on
  failure, so a totally dead API surfaced only as an unexpected sound. When you add a
  `catch`, log it.
- **OS-level state.** Hotkey registration and window z-order fail in ways no amount of
  code-reading reveals. Verify empirically — `HANDOVER.md` §9.1 documents the
  `RegisterHotKey` probe technique used to pin one such bug.

---

## 7. Deliberately stale files — do not follow or revive

- **`deploy.py`** — a generated artifact from an abandoned workflow (build to temp, prompt
  `Happy with it? Y/N`, install over a copy in `My Apps\VoiceDictation`, push via the
  GitHub Contents API). **It is not part of the build or release process. Do not run it,
  regenerate it, or treat it as a template.** It is retained only at the user's request.
  It also demonstrates exactly why §5 exists: generating it embedded a real GitHub token
  into a file that was then committed to a public repo.
- **`CLAUDE_PROMPT.md`** — formerly a near-duplicate of this file describing the same dead
  workflow. Now a pointer here.
- **`HANDOVER.md` §2 and §8** — §2's "two conflicting workflows, unresolved" question is
  settled by this file. §8's conclusion that prompt-only formatting fails was reached on a
  model that no longer exists; treat it as unverified.

---

## 11. Installing

`install.ps1` installs the app for the current user: it copies the publish output to
`%LOCALAPPDATA%\Programs\VoiceDictation`, adds a Start menu entry, and registers an
Add/Remove Programs entry so it uninstalls the ordinary way.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
.\install.ps1 -Silent -Startup      # unattended, runs at sign-in
.\install.ps1 -Uninstall            # remove it again
```

Per-user by design: no administrator rights and nothing written outside the profile.
A machine-wide install would need an MSI and an elevated prompt to achieve nothing
this app needs. The standalone exe still runs on its own; this only makes it a
properly installed application rather than a file in a build folder.

Two things the script must keep doing:

- **Never overwrite the user's own files on upgrade** - `settings.json`, `groq_key.txt`
  and the log are left exactly as they are, and survive an uninstall with `-KeepData`.
- **Never copy `models/`** from a build folder unless the target has none. They are
  606 MB of downloaded-on-demand data and would turn a ~170 MB install into ~780 MB.

There is no MSI. WiX and Inno Setup are both absent from this machine, and adding a
build dependency to produce an installer that does less than the script does was not
worth it. If one is ever wanted, WiX v4 installs as a dotnet tool.

## 10. The interface

The Settings and Guide windows follow **`docs/UI-STYLE.md`** — a Windows 11 Settings
look: Mica window, 220px left navigation rail, one rounded card per setting with a
plain-English caption, one blue accent. That file is the source of truth for every
colour, size and label; do not approximate its values or invent new ones.

- **Colours live in exactly two places**, `Ui/Palette.cs` and `Ui/Tokens.xaml`, which
  mirror each other. `Theme.cs` (the WinForms palette for the tray menu) now reads
  `Ui.Palette`, so the menu cannot drift from the Settings window. **No hex anywhere
  else.**
- **The dictation overlay is deliberately excluded** from the restyle, at the user's
  request. `Theme.OverlayDefaults` keeps its own values on purpose.
- **Settings apply as they are changed** — there is no Save button (UI-STYLE §1.4).
  Pages mutate `Ui.SettingsContext.Settings` then call `Touch()`, which applies the
  change live and coalesces the file write.
- **Light/dark** is Auto (follow Windows), Light or Dark, stored in `ThemeMode`.
  `DarkTheme` remains the *effective* mode, because the overlay and tray menu read it.

### WPF inside WinForms — three traps, each already hit

1. **No `App.xaml`.** WinForms owns `Main`, so `Ui/WpfHost.cs` creates an
   `Application` (never `Run`s it) and merges WPF-UI's `ThemesDictionary` and
   `ControlsDictionary` by hand. Omit them and every window opens **correctly sized,
   correctly rounded and completely blank** — null templates do not throw.
2. **`SystemThemeWatcher.Watch` overrides a pinned theme.** It makes a window follow
   *Windows*, so watching every window silently dragged a pinned Light back to dark.
   Only watch in Auto; `WpfHost.SetPreference` unwatches otherwise.
3. **A `Slider` raises `ValueChanged` during XAML parsing.** `Minimum="7"` coerces
   `Value` up from 0 before `InitializeComponent` has assigned the `x:Name` fields, so
   the handler runs with null controls. Every slider handler null-checks its label.

Icon names are `SymbolRegular` enum members and are **not** checked at build time — a
bad one throws `XamlParseException` at runtime, only when that page is opened. Validate
against the enum by reflection rather than by eye.

### Verifying a UI change

`dotnet build` proves nothing about whether a page renders. Build the harness pattern
used for this work: a project that compiles the app's own `.cs` and `.xaml` with
`StartupObject` pointed at a test entry point, and opens a chosen page or the tray menu
in a chosen theme.

**Render offscreen. Never bring a test window to the front.** The user works on this
machine while you build, and a window that steals focus interrupts them — they have
asked for this directly. Show the window at coordinates outside every monitor (e.g.
`(-8000, -8000)`) and capture the control with `DrawToBitmap`, rather than fronting it
and grabbing the screen.

Offscreen capture is also simply *better*: screen grabs photographed whatever happened
to be in front, needed `SetForegroundWindow` to be retried, and repeatedly lost the
hover state. The offscreen render caught the tray menu's hover pill first time.

Check both themes. The light/dark bug above was invisible until two screenshots came
back identical, and the tray menu's asymmetric hover pill was only settled by sampling
pixel colours across a row — an item reports a width 7px wider than the strip it may
paint into, so eyeballing a 4px gap is not good enough.

## 8. Architecture notes that have already caused bugs

Fuller detail in `HANDOVER.md` §9 and §12.

- **`_ = _overlay.Handle;` in the `TrayApp` constructor is load-bearing.** It forces handle
  creation on the UI thread. Without it `InvokeRequired` returns `false` from background
  threads before the first `Show()`, and the overlay silently never appears.
- **`RegisterHotKey`/`UnregisterHotKey` are thread-affine** to the owning window's message
  queue. Calling either from a `Task.Run` continuation fails *silently* and leaks the
  global registration — Escape then stays captured system-wide. Marshal via
  `_overlay.BeginInvoke`. `ToggleDictation()` must be called on the UI thread for this
  reason.
- **The overlay is `WS_EX_NOACTIVATE`** so it never steals focus — essential, because the
  result is pasted with `Ctrl+V` into whatever the user was typing in. Consequences:
  `BringToFront()` is inert, and WinForms ignores re-setting `TopMost = true`. Z-order is
  re-asserted via `SetWindowPos` on a timer. Child `Label`/`Panel` clicks do **not** bubble
  to the `Form`, so each surface is wired individually.
- **Groq retires models.** A dead chat model returns `404` and, because of the graceful
  degradation above, looks like a sound bug rather than an outage. Check the log for
  `POLISH-FAILED`, then `GET https://api.groq.com/openai/v1/models`.
- **Whisper hallucinates on near-silence**, usually `"ご視聴ありがとうございました"`. Audio
  is gated on `AudioRecorder.SpeechDetected`; a length check cannot catch it, because a
  long silent recording passes easily.
- **Tray icons are drawn, not extracted.** Filled shapes survive the drop to 16px;
  antialiasing turns a 1px stroke into two half-lit pixels, so outlined designs go grey
  rather than merely small.

---

## 9. Testing

### The formatter has a test suite — run it

```powershell
# dotnet test has no --source switch, and NuGet.config (§3) means restore cannot be
# skipped, so restore explicitly first. Only needed when packages change.
dotnet restore "tests\VoiceDictation.Tests.csproj" `
  --source "https://api.nuget.org/v3/index.json" `
  --source "C:\Users\grant.rogers\.nuget\packages"

dotnet test "tests\VoiceDictation.Tests.csproj" --no-restore
```

xUnit, ~20 cases, runs in well under a second. **Run it after any change to
`MessageFormatter.cs`.** It already caught two live bugs the moment it was written.

`MessageFormatter.cs` is deliberately a separate top-level file, free of WinForms, NAudio
and network dependencies. The test project **compiles that exact source file** via
`<Compile Include="..\MessageFormatter.cs" Link="..." />` rather than referencing the app
assembly — the app is a self-contained `WinExe` pinned to `win-x64`, which a plain
`net8.0` test project cannot reference. There is only one copy of the logic.

The app project excludes `tests/**` from its glob (§3's csproj). If you add source files
under `tests/`, they stay out of the app automatically; do not remove that exclusion.

Cases are drawn from dictation output that actually broke, and the `Regression_*` tests
each name the bug they lock down. When you fix a formatter bug, add the failing input as
a `Regression_*` case first.

### The stress suite — synthesized speech, run on GitHub

`.github/workflows/stress.yml`, two tiers split by what they cost.

| tier | what it does | when |
|---|---|---|
| **fast** | formatter invariants over a corpus **and 25,000 generated transcripts** | every push and PR, seconds |
| **speech** | Windows TTS → the app's own `LocalWhisper` → the app's own `MessageFormatter` | weekly + `workflow_dispatch`, minutes |

```powershell
# fast tier, locally
dotnet restore "tests\VoiceDictation.Tests.csproj" --source "https://api.nuget.org/v3/index.json"
dotnet test "tests\VoiceDictation.Tests.csproj" --no-restore

# speech tier, locally (downloads a ~150MB ggml model on first run)
dotnet run --project "tests\stress\VoiceDictation.Stress.csproj" -- --rounds=2
```

**Write invariants, not just examples.** Every formatter bug this project has shipped
was a rule that worked on the examples in front of its author and failed on the next
message. An example proves one input works; an invariant proves a class of inputs
cannot break. The hand-written corpus found **nothing**; adding the generated one found
**187 failures in four real bugs** within a minute. The invariants that earn their keep:

- **no word is lost** — `StripTrailingCommentary` once silently deleted everything
  after a line beginning "Let me know"
- **idempotent** — the output is re-formatted on every preview update, so a rule that
  changes its own output makes the preview flicker and the paste differ from the screen
- **greeting and sign-off each get their own line** — the hard requirement, and the one
  that must hold with no cleanup model running at all
- **no transcription artifact survives** — `>>`, `[BLANK_AUDIO]`, CJK hallucinations

`TranscriptFuzzer` is seeded; a failure prints the seed, and replaying it through
`TranscriptFuzzer.Build(seed)` reproduces the exact input. `SoakTests` runs 25,000 in
one test and reports violations **grouped by rule**, because "117 failures, all the
same shape" is a diagnosis and a list of failing seeds is not.

**The speech tier asserts invariants, never accuracy.** No formatter can restore a word
the recogniser never heard, so word accuracy is printed to watch (median 100%, worst
46% on the Base model) rather than asserted. A suite that fails for something this repo
cannot fix gets ignored.

**What CI cannot test, and never will.** A GitHub runner has no GPU, no microphone and
no interactive desktop, so the tray, global hotkeys, the overlay, clipboard paste,
audio capture and the local cleanup model are all out of reach. Those still need a live
probe or the trace log on a real machine (§6).

Two project-layout traps, both already hit:

- `tests/stress/` is a **separate project nested inside `tests/`**, so
  `VoiceDictation.Tests.csproj` must `<Compile Remove="stress\**" />`. Without it the
  default glob swallows the stress sources (which need `System.Speech`) *and* its
  generated `obj\**\AssemblyInfo.cs`, failing with `CS0579` duplicate attributes. Same
  lesson as the app excluding `tests/**`, one level down.
- `dotnet test` has **no `--source` switch**, so `NuGet.config` (§3) means restore must
  be a separate step. The workflow does this; so must you.

`Log` was moved out of `voice-dictation-program.cs` into **`Log.cs`** so `LocalWhisper`
can be compiled into the stress project without dragging in WinForms and NAudio.

### Everything else is still manual

- Anything touching the OS (hotkeys, z-order, audio, tray) needs a live probe or the trace
  log (§6). `HANDOVER.md` §9.1 documents the `RegisterHotKey` probe technique.
- Sound and icon changes need the user's eyes and ears. Render icon options and show them
  before committing to one.
