# ChatGPT Desktop Tabs

**Your existing ChatGPT desktop app, now with conversation tabs.**

[English](README.md) · [繁體中文](README.zh-TW.md)

Windows · Rust / Win32 (v0.6.0-alpha.8 preview) · Legacy C# / WPF (v0.5.6)

ChatGPT Desktop Tabs is an unofficial Windows companion that adds a compact conversation tab bar to the existing ChatGPT desktop app. Keep the original sidebar, projects, Chat, Work and Codex interface; switch between your frequently used conversations from the top of the window.

It is a native overlay, not a browser extension, embedded website, replacement ChatGPT client or modification of the official application. It uses your existing signed-in desktop app and does not require an OpenAI API key.

## Latest release — Rust preview

[Download v0.6.0-alpha.8 for Windows x64](https://github.com/Naos2w/ChatGPT-Desktop-Tabs/releases/tag/v0.6.0-alpha.8). This is a portable, unsigned preview: extract the ZIP, open the official desktop app, and double-click `Start-Tabs.cmd`. No .NET runtime or additional ChatGPT login is needed. Stop the legacy tab rail first; both editions share single-instance protection. See the [Rust build and verification notes](rust-native/README.md).

| Improvement | Local verification |
| --- | --- |
| Native Rust / Win32 runtime | 21–24 MiB working set; historical WPF sample 152–162 MiB (different runs). |
| Priority navigation | Clicks supersede background scans; completion wakes the UI without waiting for a polling timer. |
| Instant foreground return | Two focus returns observed within the same 20 ms sampling interval; cache is validated against window geometry and DPI. |
| Background status sync | Adaptive 3–10 second polling, with guarded UI Automation navigation only on deliberate clicks. |
| Verification | 22 unit tests passed; short memory sampling showed no sustained increase. Long-duration and high-frequency interaction testing remains pending. |

Rust currently supports direct **+** on the current conversation, tab switching, removal, wheel scrolling and theme toggling via **⋯**. The WPF search picker, keyboard shortcuts, settings menu and full accessibility are not yet ported. Rust stores its own state in `rail-rust.json` and can read legacy settings when that file does not exist. It does not automatically install a startup task on other computers; see the portable package instructions for optional Windows logon startup.

## Legacy WPF edition (v0.5.6)

The remaining screenshots, controls and build instructions describe the retained WPF edition.

## Preview

**Dark mode**

![Dark-mode tab bar with a running indicator, completed and unread icons, an unread icon and an idle icon](docs/images/tab-bar-dark.png)

**Light mode**

![Light-mode tab bar showing the same sample conversations and status icons](docs/images/tab-bar-light.png)

These are previews rendered by the actual WPF tab bar using fictional conversation titles, not screenshots of a signed-in account.

## Features

| Feature | Description |
| --- | --- |
| Native desktop integration | Attaches a thin tab strip to a measured available area of the official app's title bar. |
| Conversation tabs | Add existing conversations from the official sidebar, search by title or section, and switch from the tab bar. |
| Activity indicators | Compact vector icons for running, observed completion, unread updates, idle, attention and errors. |
| Background synchronization | Reads exposed status information independently for each saved tab without automatically opening conversations. |
| Smooth horizontal scrolling | Vertical and native horizontal mouse-wheel input, accumulated motion, immediate direction reversal, overflow arrows and edge fades. |
| Persistent workspace | Restores saved tabs and appearance preferences after restarting the companion. |
| Stable layout | Status changes preserve tab width and click targets; background polling does not rebuild the tab controls. |
| Single-instance protection | Prevents duplicate overlays within the same Windows session. |
| Light and dark themes | Switch the companion theme from its menu; animations respect Windows animation preferences. |

## Quick start

### Requirements

- Windows with the official ChatGPT desktop app installed and signed in.
- .NET 9 SDK when building from source: [Download .NET 9](https://dotnet.microsoft.com/en-us/download/dotnet/9.0).
- .NET 9 Desktop Runtime if running an already-built executable instead of building it.

The legacy WPF edition is built from source; the portable Rust preview is available above.

### Run from source

Clone the repository:

```powershell
git clone https://github.com/Naos2w/ChatGPT-Desktop-Tabs.git
cd ChatGPT-Desktop-Tabs
```

Open the official ChatGPT desktop app, then run:

```powershell
.\start-tabs.bat
```

The launcher builds the companion if the current executable is missing and then starts it. No additional ChatGPT sign-in is required. The tab bar follows the official foreground window and hides when you switch to another application. Repeated launches do not create additional tab bars.

## Usage

| Action | How to use |
| --- | --- |
| Add the current conversation | Click **+** to add the conversation you are viewing directly. If it is already saved, reveal its existing tab. |
| Find another conversation | Choose **⋯ → 搜尋並加入既有對話…** to refresh and search the official sidebar, then select a conversation. |
| Switch conversations | Click the conversation tab. |
| Remove a tab | Click **×**; this removes only the saved shortcut, never the original conversation. |
| Scroll left / right | Hover the tab bar and scroll the wheel up / down, use a horizontal wheel, or click the arrows. |
| Settings | Click **⋯** to change the theme, reconnect to the desktop app or quit the companion. |

Expand the relevant section in the original ChatGPT sidebar if a conversation is not available in the picker. The companion excludes ambiguous title-and-section pairs rather than guessing which conversation to open.

### Keyboard shortcuts

These shortcuts apply while the companion has keyboard focus. They are not global Windows hotkeys.

| Shortcut | Action |
| --- | --- |
| `Ctrl + T` | Add the current conversation directly |
| `Ctrl + 1` – `Ctrl + 9` | Select the corresponding saved tab |
| `Esc` | Close the companion's picker or notice |

## Status indicators

The tab bar uses low-saturation, theme-aware vector icons rather than text badges.

| Icon appearance | Meaning |
| --- | --- |
| ◌ Light-blue rotating arc | Running — the official interface exposes an active processing signal. |
| ✓ Muted green check | Observed completion or end of execution; not a guarantee of task success. |
| ○ Lavender hollow circle | Unread update; completion has not necessarily been established. |
| ⊖ Gray minus-circle | Idle — the observed sidebar row does not show an active processing marker. |
| △ Amber warning triangle | An explicit attention or approval signal. |
| ⊗ Red circled cross | An explicit error signal. |
| – Subtle gray dash | Status is unavailable, ambiguous or stale. |

Unread and execution status are tracked separately. A green check and a lavender ring can appear together. Once the official unread marker clears, the unread indicator disappears without discarding the previously observed completion state.

Hover over a tab for its full status description.

### How synchronization works

The companion uses read-only Windows UI Automation to inspect accessible conversation rows and status markers. It polls approximately every three seconds in the foreground and five seconds in the background when saved tabs exist. It also attempts to synchronize while the desktop app is minimized.

Status polling does not change the selected conversation, submit messages or take focus away from other applications. It retains the last reliable observation through transient failures; missing or stale signals eventually become unknown. A row without a running marker is not evidence of successful completion.

## Build and verify

Build the application manually:

```powershell
dotnet build -c Release -o bin\rail-v0.5.6
```

Run the current build:

```powershell
.\bin\rail-v0.5.6\ChatGPT.Workspace.Native.exe
```

Run the WPF, state-machine and scrolling regression checks:

```powershell
$exe = (Resolve-Path .\bin\rail-v0.5.6\ChatGPT.Workspace.Native.exe).Path
$p = Start-Process $exe -ArgumentList '--rail-self-test','--output','rail-test.txt' -Wait -PassThru
Get-Content rail-test.txt
$p.ExitCode
```

An exit code of `0` indicates a passing run. Version 0.5.6 passed 146 local regression checks (48 tab-bar UI and conversation-selection, 43 activity and header-identification, 24 scroll-model, 19 scroll-UI and 12 version-compatibility checks).

Optional read-only desktop probe and mock preview:

```powershell
Start-Process $exe -ArgumentList '--probe-tabs','--output','rail-probe.txt' -Wait
Start-Process $exe -ArgumentList '--rail-preview','--output','rail-dark.png' -Wait
```

The probe requires the official desktop app to be running. The preview uses fictional data. Neither is a substitute for a full live navigation test.

## Architecture

```text
Official ChatGPT desktop app
           ↕ Windows UI Automation
Sidebar discovery and activity observations
           ↓
Per-tab state tracking
           ↓
Native WPF tab bar
```

| Source | Responsibility |
| --- | --- |
| `NativeSidebar.cs` | Discover and navigate exposed official conversation controls. |
| `NativeActivity.cs` | Interpret activity observations and track each conversation's state. |
| `NativeTabRail.xaml` / `.xaml.cs` | Native tab-bar layout, interaction and window attachment. |
| `RailStatusIcons.cs` | Theme-aware vector status icons and running animation. |
| `RailScrollMotion.cs` | Smooth horizontal motion and boundary handling. |
| `RailTracking.cs` | Foreground visibility, safe placement and polling cadence. |
| `TabRailStore.cs` | Persist locally saved conversation shortcuts and theme. |

## Privacy and compatibility

- The companion stores saved conversation titles, section keys and theme preferences locally at `%LOCALAPPDATA%\ChatGPTWorkspaceNative\rail.json`.
- It does not collect conversation bodies, account credentials, cookies or API keys, and does not send telemetry or run an external service.
- Private configuration, diagnostic logs and real-account screenshots are excluded from the repository. Published preview images contain only fictional sample data.
- The overlay does not inject code into ChatGPT or modify the official application's files.

### Compatibility check

v0.5.4 added support for both text-based conversation titles and the newer title button. v0.5.5 adds the current conversation directly and recognizes a uniquely marked visible sidebar row when the header does not expose a title. Conflicting or ambiguous signals are not used. A read-only probe on Windows package `26.1212.2500.0` (December 15, 2026) verified conversation-header matching, sidebar discovery, title-bar placement and running/unread markers. Live conversation switching was not exercised during this check.

v0.5.6 automatically detects the version of the running official app, then reuses normal read-only sidebar snapshots to assess compatibility. Choose **⋯ → 相容性** to see the detected version and request another check. Three consecutive eligible foreground failures trigger an attention notice when the rail is visible; successful reads recover automatically. Background, minimized and narrow-window failures are ignored. The local `compatibility.json` report records only the detected version, check time and diagnostic flags/counts, not conversation titles or content. This is a diagnostic, not an automatic patch or updater; if the rail cannot appear, inspect the local report instead.

### Known limitations

- This is an independent companion, not an official ChatGPT extension. Changes to the desktop app's accessibility interface may affect navigation or status detection.
- Hidden or collapsed sections, renamed or moved conversations, duplicate titles and minimized windows may make status or navigation unavailable.
- The running and unread signals have been observed on a real desktop installation. Completion transitions are covered by regression tests, but live completion and all cross-section navigation cases are not guaranteed.
- A tab is a navigation shortcut within the existing desktop app. It is not a separate ChatGPT process or a guarantee of simultaneous execution.

## Feedback

If you encounter a problem, open a [GitHub issue](https://github.com/Naos2w/ChatGPT-Desktop-Tabs/issues). Include the companion version, Windows version, official desktop app version if available, and steps to reproduce. Remove private conversation titles, personal information and credentials from any screenshot or log before attaching it.

## License and disclaimer

The source is publicly viewable. A separate open-source license has not yet been selected.

This independent project is not affiliated with, sponsored by or endorsed by OpenAI. ChatGPT and the official desktop app belong to their respective owners.
