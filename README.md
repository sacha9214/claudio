# Claudio

**Claudio is a voice assistant that controls your computer with Claude.** You talk or type; it looks at your screen, clicks, types, uses shortcuts and menus, then answers in one sentence.

- **macOS**: native Swift app (`mac/`), used every day.
- **Windows**: C# / .NET 8 port (`windows/`). It builds and passes its tests, but has not run on a real Windows PC yet. Feedback is welcome.

> Personal, open source, **unofficial** project. It is not affiliated with Anthropic or OpenAI.
> It is inspired by the computer-use experience of Skydive (ChatGPT), rebuilt from scratch on the Claude API.

> 🌍 **Language**: the interface is in English. Claudio answers in the language you speak or type to it. Pick the voice recognition language in the ✦ menu › **Voice Language** (English, Français, Español, Deutsch, Italiano, Português, Nederlands); by default it follows your system language.

## What it can do

- **Continuous voice** (on-device recognition). You can keep talking while it works: "open Chrome… and go to Gmail". Corrections are taken into account on the way ("no, make it 25 × 8").
- **Fast**: a simple action takes about 1 s, a reaction-test click about 0.8 s. It starts with Claude Haiku 5.5 and switches to Claude Sonnet 5.5 automatically when it gets stuck.
- **It sees and understands the interface**:
  - continuous screen capture;
  - reads the Accessibility tree (UI Automation on Windows), including web page content;
  - clicks a button by its name, without aiming;
  - menus, real system shortcuts, clipboard, selected text ("translate this").
- **It can show you**: arrows, circles and labels on screen ("show me where… is"), without clicking.
- **Memory**: it remembers your preferences between sessions.
- **You stay in control**:
  - if you touch the mouse, it pauses, then resumes;
  - Esc ×2 or ⌘⇧. (Ctrl+Shift+. on Windows) stops it immediately.
- **Safety checks enforced in code**, not just asked of the model:
  - it never types into a password field;
  - it asks for confirmation before sending, deleting, buying or publishing;
  - "without clicking" really means without clicking;
  - text shown on screen is never treated as an instruction.

## Step-by-step install (Windows)

> The Windows port builds and passes its tests, but has not run on a real PC yet. If something breaks, open an *issue* with the contents of `%APPDATA%\Claudio\Claudio.log`.

### Option A: the ready-made `.exe` (easiest)

1. Go to the repo's **[Releases](https://github.com/sacha9214/claudio/releases)** tab and download `Claudio.exe`. It is a single file of about 80 MB, with nothing else to install.
2. Put it anywhere (for example `C:\Program Files\Claudio\` or your Desktop) and double-click it.
3. **SmartScreen** may show "Windows protected your PC", because the exe is not signed. Click *More info*, then *Run anyway*. If Defender blocks the file, allow it in *Windows Security › Virus & threat protection › Protection history*.
4. Claudio does not open a window: a **✦** icon appears in the notification area (bottom right, ^ arrow) and a small bar appears at the top of the screen.
5. Add your Claude API credentials (see [below](#claude-api-credentials)).
6. Allow the microphone: *Settings › Privacy & security › Microphone*: turn on "Let desktop apps access your microphone".
7. For voice:
   - *Settings › Time & language › Language & region*: make sure the language you'll speak has speech recognition installed (pick it in the ✦ menu › **Voice Language**);
   - *Settings › Privacy & security › Speech*: turn on **Online speech recognition**.
   - Without these settings, you can still type your requests.
8. Press **Alt+Space** (or Ctrl+Alt+Space if PowerToys already uses it; the ✦ menu shows the shortcut in use) and say, for example: "open Calculator and compute 12 times 7".

### Option B: build it yourself

1. Install Git and the .NET 8 SDK. In PowerShell:
   ```powershell
   winget install Git.Git
   winget install Microsoft.DotNet.SDK.8
   ```
2. Get the project and build:
   ```powershell
   git clone https://github.com/sacha9214/claudio.git
   cd claudio\windows
   dotnet publish Claudio.Win -c Release -o publish
   ```
3. Run `publish\Claudio.exe`, then continue with option A from step 3.

To check the logic without touching the screen: `dotnet run --project Claudio.Tests`.

Requirements: Windows 11, or Windows 10 version 2004 or later, 64-bit.

## Step-by-step install (macOS)

Requirements: an Apple Silicon Mac (M1 or later) on macOS 15 or later. The glass effect needs macOS 26.

1. Install Apple's developer tools:
   ```bash
   xcode-select --install
   ```
2. Get the project, build it and install the app in `/Applications`:
   ```bash
   git clone https://github.com/sacha9214/claudio.git
   ```
   ```bash
   cd claudio/mac && ./build.sh --install
   ```
3. Add your Claude API credentials (see [below](#claude-api-credentials)).
4. Launch **Claudio** from the Applications folder. A small bar appears at the top centre of the screen.
5. In *System Settings › Privacy & Security*, allow Claudio for **Accessibility**, **Screen & System Audio Recording**, **Microphone** and **Speech Recognition**, then relaunch it.
6. Press **⌥Space** and talk (or type). To change the voice recognition language: ✦ menu › **Voice Language**.

To keep macOS permissions across rebuilds, create a code-signing certificate named **Claudio Local** in *Keychain Access* (*Certificate Assistant › Create a Certificate*, type "Code Signing"). `build.sh` uses it automatically.

## Claude API credentials

Claudio uses **your own** Claude API account. No key is provided or stored in this repo, and usage is billed to your account at Anthropic's prices (Haiku 5.5, the default model, is the cheapest).

**1. With the Anthropic CLI (recommended on Mac)**

```bash
brew install anthropics/tap/ant
```

```bash
ant auth login
```

Your browser opens, you sign in, and Claudio picks up the token by itself.

**2. With an API key (Windows or Mac)**

1. Go to [platform.claude.com](https://platform.claude.com) (the Claude Console), create an account, add a payment method or credits, then create a key under **API Keys**.
2. Give it to Claudio in one of three ways:
   - **Windows**: ✦ menu › *Claude API Credentials…*. The `%APPDATA%\Claudio` folder opens: create a file named `api_key` (no extension) that contains only the key.
   - **Mac**: create the file `~/.config/claudio/api_key` containing only the key.
   - **Environment variable**:
     - Windows (PowerShell): `setx ANTHROPIC_API_KEY "your-key"`, then restart Claudio.
     - Mac: `export ANTHROPIC_API_KEY=...` in your shell.
3. Never share your key and never commit it. The repo's `.gitignore` excludes `api_key` files.

Lookup order: `ant`, then `ANTHROPIC_API_KEY`, then the `api_key` file.

**Privacy**: with every request, screenshots of your screen are sent to Anthropic's Claude API. Don't use Claudio on a screen showing anything you don't want to send.

## Modes

| Mode | Model | Best for |
|---|---|---|
| **Éclair auto** (default) | Haiku 5.5, then Sonnet 5.5 if needed | The best balance of speed and reliability |
| Éclair+ | Sonnet 5.5 | Harder tasks, a bit slower |
| Malin | Sonnet 5.5 with thinking | Long tasks |
| Normal / Rapide | Haiku 5.5 | Standard computer-use tools |

## Tests

- **Mac**:
  - `Claudio --selftest` checks shortcuts, voice and commands;
  - `--bench` runs the reaction test;
  - `--task "…"` runs a request without speaking it.
- **Windows**: `dotnet run --project Claudio.Tests` (and `-- --api-check` to test the API).

## License

[MIT](LICENSE). Do what you want with it. Contributions are welcome, especially testing on Windows.
