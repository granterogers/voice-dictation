<div align="center">

<img src="docs/tray-icons.png" width="150" alt="Idle and recording tray icons">

# Voice Dictation

**Talk. It types.**

Press <kbd>Win</kbd>+<kbd>\\</kbd> anywhere in Windows, speak naturally, and polished text
lands at your cursor — punctuated, capitalised, paragraphed and ready to send.

**Cloud or fully offline.** Switch to offline and nothing leaves your PC.

![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4)
![Windows](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4)
![Offline capable](https://img.shields.io/badge/offline-capable-success)
![Tests](https://img.shields.io/badge/tests-60%20passing-success)
![Build](https://img.shields.io/badge/warnings-0-success)

<img src="docs/overlay-dark.png" width="420" alt="The dictation overlay showing live, formatted text">

</div>

---

## Why bother?

Dictation tools generally hand you a wall of lowercase text with no punctuation, and you
spend the time you saved cleaning it up. This one does the cleanup for you.

| Without it | With it |
|---|---|
| Type the message, fix the typos | Say the message |
| Add the punctuation yourself | Punctuation, capitalisation and paragraphs applied automatically |
| Reformat into something sendable | Greeting, body and sign-off already laid out |
| Switch to a dictation app, copy, switch back | Pastes straight into whatever you were already typing in |
| Wait for it to notice you stopped talking | Finishes a few seconds after your last word — background noise doesn't hold it open |

Most people speak several times faster than they type. The point of this app is to stop
giving that advantage straight back in editing.

It is genuinely **system-wide**: email, chat, a code comment, a form field, a ticket. If
you can type into it, you can talk into it.

---

## Cloud or offline

<img src="docs/settings-processing.png" width="430" align="right" alt="Processing settings">

**Cloud** (default) uses Groq — fastest, and nothing to install.

**Offline** runs everything on your machine. Speech goes through whisper.cpp in-process,
and cleanup through a local llama.cpp model. No account, no connection, nothing uploaded.

It's a deliberate switch, not auto-detection: probing connectivity is unreliable, and a
mode that changes under you is worse than one you set once.

<br clear="right">

|  | Cloud | Offline |
|---|---|---|
| Speech | Groq `whisper-large-v3-turbo` | **the same model**, via whisper.cpp in-process |
| Cleanup | `openai/gpt-oss-120b` | your local llama.cpp model |
| Structure | deterministic formatter | **identical** |
| Speed | ~1–2 s | slower — it's your CPU doing the work |
| Needs internet | yes | no |
| Your speech leaves the PC | yes | **never** |

Turning offline on fetches what's missing. On a machine that already has a llama.cpp build
and a GGUF model — another local-AI app, for instance — those are **reused rather than
re-downloaded**, which can turn several gigabytes into none. Otherwise it's ~1.8 GB of
speech models and a ~24 MB CPU build of llama.cpp.

> **Offline cleanup is verified, not trusted.** Small local models tend to narrate rather
> than answer — *"Plan: 1. Identify greeting…"*. Replies that don't look like a cleanup of
> what you said are discarded and the raw transcript kept. That costs almost nothing,
> because the transcript is already punctuated and the formatter supplies the structure.

---

## What it looks like

The overlay rises out of the system tray and shows your words **as they are being tidied**,
not as raw transcript. It grows as you speak and never steals focus from what you're typing in.

<div align="center">
<img src="docs/overlay-dark.png" width="430" alt="Overlay, dark">
&nbsp;&nbsp;
<img src="docs/overlay-light.png" width="430" alt="Overlay, light">
</div>

Settings are collapsible, so the window stays small and you only open what you need. The
overlay preview is the **real overlay**, so what you see while adjusting opacity and colours
is exactly what you get.

<div align="center">
<img src="docs/settings-dark.png" width="430" alt="Settings, dark">
&nbsp;&nbsp;
<img src="docs/settings-light.png" width="430" alt="Settings, light">
</div>

A built-in guide covers the parts that aren't obvious:

<div align="center">
<img src="docs/guide-dark.png" width="700" alt="Getting Started guide">
</div>

---

## Features

| | |
|---|---|
| 🎙️ **Global hotkey** | <kbd>Win</kbd>+<kbd>\\</kbd> from any application, or click the tray icon |
| 🔒 **Runs fully offline** | Local speech and local AI cleanup — nothing uploaded |
| ✨ **AI cleanup** | Grammar, punctuation and message structure applied before pasting |
| 📝 **Live formatting** | The preview is formatted as you speak, not after |
| 🤫 **Listens for words, not silence** | A fan or background chatter won't keep the recording open |
| ⏱️ **Stops by itself** | Finishes after a configurable pause — default 5s |
| 🖱️ **Click to finish, X to discard** | No need to reach for the keyboard |
| 🎨 **Light and dark themes** | Applies to every window, including the overlay |
| 🔊 **Sound schemes** | Five presets chosen by measuring length and loudness, with per-sound overrides |
| 📐 **Overlay that grows** | Expands upward to fit what you've said; never covers the taskbar |
| 🧠 **Your own prompt** | Tell the AI to be formal, casual, British — whatever you need |

---

## How it works

```
 Win+\  ──▶  record  ──▶   speech-to-text  ──▶   cleanup  ──▶  formatter  ──▶  Ctrl+V
                 │        Groq │ whisper.cpp    Groq │ llama.cpp   (structure)
                 │
                 └── live preview, formatted and shown in the overlay as you speak
```

The final text always passes through a **deterministic formatter** after the model, so
greeting, paragraph and sign-off structure land whatever the model returns. That is also
what makes a small offline model viable: it only has to handle grammar, never layout.
The formatter is the part covered by the test suite.

> Groq retires models periodically. A dead model returns `404`, and because cleanup degrades
> gracefully to the raw transcript, the only symptom is an error sound and untidied text —
> check `voice-dictation.log` for `POLISH-FAILED`, then
> `GET https://api.groq.com/openai/v1/models` for what is currently available.

---

## Quick start

**Requirements** — Windows 10/11 (x64) and [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
A free [Groq API key](https://console.groq.com) for cloud mode; nothing extra for offline.

```powershell
git clone https://github.com/granterogers/voice-dictation.git
cd voice-dictation

dotnet publish voice-dictation.csproj -c Release -r win-x64
```

For cloud mode, put your key in `groq_key.txt` next to the built `VoiceDictation.exe`. (If
it's missing on first run, the app opens a file picker and copies the key into place.) For
offline mode, open **Settings → Processing → Offline** and let it set itself up.

The result is a self-contained single-file executable — no .NET install needed on the
machine that runs it. Drop a shortcut in `shell:startup` to have it there every morning.

---

## Controls

| Action | What it does |
|---|---|
| <kbd>Win</kbd>+<kbd>\\</kbd> | Start dictating; press again to finish and paste |
| **Left-click the tray icon** | Start dictating; click again to finish |
| **Click the overlay** | "I've finished speaking" — cleans up and pastes |
| **Click the ✕ on the overlay** | Cancel — nothing is pasted |
| <kbd>Esc</kbd> | Cancel — nothing is pasted |
| **Right-click the tray icon** | Getting Started, Settings, Quit |

The tray icon is **blue** when idle and **red** while listening.

Dictation also stops on its own once you've been quiet for a few seconds. It measures that by
watching whether new *words* are still arriving, not whether the microphone is quiet — so
background noise doesn't hold it open. Set the delay (or switch it off) under
**Settings → Finish Dictation**.

---

## Settings

| Section | What's in it |
|---|---|
| **Processing** | Cloud or Offline, and one-click setup of the offline models |
| **Appearance** | Light / dark, applied to every window including the overlay |
| **Finish Dictation** | Seconds of no speech before it finishes; `0` disables auto-stop |
| **Sounds** | Enable, volume, five schemes with preview, or pick each sound yourself |
| **Overlay** | Separate title and text sizes, opacity, background/text/status colours |
| **Microphone** | Input device |
| **AI Cleanup Prompt** | The instructions sent to the model — make it formal, casual, British… |

Everything is stored in `settings.json` beside the executable.

---

## Troubleshooting

`voice-dictation.log`, written next to the executable, records each dictation cycle: the
sounds played and the line that triggered each one, the capture mode, and `RAW` →
`POLISHED` → `FORMATTED` text. **It never records your API key.** Start there.

| Symptom | Look for |
|---|---|
| Text isn't being cleaned up | `POLISH-FAILED`, or `LOCAL-LLM-REJECTED` if the local model rambled |
| An unexpected sound | `SOUND` lines name the exact call site |
| It stops too early or too late | `AUTO-STOP` records measured idle time against your threshold |
| Nothing pasted, "no connection" | `OFFLINE` / `PREVIEW-FAILED` — the service was unreachable |
| Pasted text looks truncated | `TRANSCRIBE-FAILED` / `PARTIAL-DISCARDED` |
| Nothing pasted at all | `NO SPEECH` — the recording never crossed the speech threshold |
| Offline cleanup not happening | `LLM-HOST` lines say what it found and whether it started |

---

## Development

```powershell
# Build (the --source flags are required; see AGENTS.md §3)
dotnet publish voice-dictation.csproj -c Release -r win-x64 `
  --source "https://api.nuget.org/v3/index.json" `
  --source "$env:USERPROFILE\.nuget\packages"

# Tests
dotnet restore tests\VoiceDictation.Tests.csproj --source "https://api.nuget.org/v3/index.json" --source "$env:USERPROFILE\.nuget\packages"
dotnet test tests\VoiceDictation.Tests.csproj --no-restore
```

| File | What's in it |
|---|---|
| `voice-dictation-program.cs` | Tray app, overlay, audio capture, the pipeline |
| `MessageFormatter.cs` | Deterministic text structuring + cleanup verification — **under test** |
| `SpeechIdleTracker.cs` | Decides when you've stopped talking — **under test** |
| `LocalWhisper.cs` | Offline speech-to-text via whisper.cpp |
| `LocalLlm.cs` | Finds and talks to a local llama.cpp server |
| `LocalLlmHost.cs` | Starts one when there isn't one, reusing cached builds and models |
| `Ui/` | Settings and Getting started windows (WPF), and the one colour palette |
| `Theme.cs` / `AppIcons.cs` | WinForms palette for the tray menu; icon drawing |
| `tests/` | xUnit suite, 64 cases |

Stack: .NET 8 · Windows Forms + WPF · NAudio · Whisper.net · WPF-UI · Groq API · llama.cpp.

The Settings and Getting started windows follow [`docs/UI-STYLE.md`](docs/UI-STYLE.md):
a Mica window, a left navigation rail, and one rounded card per setting.

> **Working on this with an AI assistant?** Read [`AGENTS.md`](AGENTS.md) first — it is the
> canonical instruction set, and [`HANDOVER.md`](HANDOVER.md) carries the engineering history
> behind several non-obvious decisions.
