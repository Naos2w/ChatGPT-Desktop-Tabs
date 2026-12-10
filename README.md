# ChatGPT Desktop Tabs

An **unofficial Windows companion** for the ChatGPT desktop app, built with C# and WPF. Current version: **v0.5.2**.

This independent project is not affiliated with or endorsed by OpenAI. It uses public Windows UI Automation controls and does not require an OpenAI API key.

This release uses the real installed ChatGPT desktop application. The default launch opens only a narrow native tab strip over a measured unused portion of its title bar. It does not embed a website, change the official app files, or replace its Chat/Work/Codex/Projects/Recents UI.

## Start

Requirements: Windows, the official ChatGPT desktop app, and the .NET 9 SDK for building from source (.NET 9 Desktop Runtime for a compiled executable).

Clone or download the repository, open the official ChatGPT desktop app, then run `start-tabs.bat` from the project directory. The launcher builds the companion if necessary. The companion follows the foreground ChatGPT window and hides when another application is active for more than 750 ms. v0.4.1 enforces one running rail per Windows session; repeated launches exit without creating competing overlays. Position is updated only when geometry changes. Transient accessibility failures preserve the last valid title-bar slot and do not destroy/recreate the tab controls. The old v0.3 manager is preserved only via the optional `--manager` argument; it is no longer the default.

## Use

- Click + and choose a conversation from the official sidebar. Search matches its exact accessibility title or section. Expand the original sidebar/section if it is not exposed.
- Click a tab to request navigation in the real official app. The active highlight is based on an independently matched title, not just a click.
- Click × to remove the shortcut, never the official conversation.
- Hover the tab strip and use the regular mouse wheel: up scrolls left, down scrolls right. Native horizontal-wheel input delivered to the strip is supported. Fractional wheel deltas accumulate into one smooth ease-out motion; direction reversal cancels old queued travel. Left/right arrows scroll a viewport-relative distance, disable at the ends, and edge fades indicate hidden tabs. Explicitly opening a tab reveals it, while status polling preserves scroll position. Windows reduced-animation preferences are respected.
- Readable status chips: blue `執行中` (running), green `已完成` (observed completion/end), purple `未讀` (unread), amber `待處理` (needs action), red `錯誤` (error), and gray `閒置` / `未確認` (idle / unknown). Unread is tracked independently, so a completed tab may also display an unread label. Reading the conversation clears the unread label when the official marker clears, without erasing the observed completion state. Status comes only from public official accessibility controls. Two separated observations of a ready composer or newly unread result after a known running state establish observed ending; no marker alone never establishes completion. Stale or inaccessible rows become unknown. Status is not persisted.
- One session-scoped named mutex protects normal startup and the optional manager across v0.4.1+ releases; duplicate launches exit, and lock access failures fail closed.
- The ⋯ menu changes light/dark theme, reconnects, or closes the strip. Ctrl+1–9 works while the strip has keyboard focus.
- Duplicate title/section pairs are excluded rather than guessed. If a conversation is renamed, moved, no longer exposed, or ambiguous, re-add it. Tab switching across modes or collapsed sections is not guaranteed.
- Only explicit saved title/section keys and theme are stored locally in %LOCALAPPDATA%\ChatGPTWorkspaceNative\rail.json. No message body, API key, cookies, token, network service, or official application modifications.

## Build and tests

Requires Windows and .NET 9 Desktop Runtime (SDK for building). Use a separate output path so a running older manager is not overwritten.

```powershell
dotnet build -c Release -o bin\rail-v0.5.2
$exe = (Resolve-Path .\bin\rail-v0.5.2\ChatGPT.Workspace.Native.exe).Path
Start-Process $exe -ArgumentList '--rail-self-test','--output','rail-test.txt' -Wait
Start-Process $exe -ArgumentList '--probe-tabs','--output','rail-probe.txt' -Wait
Start-Process $exe -ArgumentList '--rail-preview','--output','rail-dark.png' -Wait
```

Optional live switch test: only run when official ChatGPT Desktop is in the foreground, with no unsaved draft. The test selects one uniquely identifiable visible conversation and attempts to restore the original. It never sends messages. Check the result rather than assuming an invocation succeeded.

Known limitations: this is a separate non-injected native overlay, not an official in-process extension. UI Automation is dependent on the current desktop release; the initial background invocation did not verify an alternate conversation, and foreground navigation requires real end-to-end validation. The preview uses sample titles.

Official keyboard commands: https://learn.chatgpt.com/docs/app/commands

## Privacy and compatibility

The companion reads conversation titles, section labels and exposed status markers locally through Windows UI Automation. Saved tabs and appearance settings remain in the user's local application-data directory. Diagnostic output, generated previews and personal settings are excluded from version control. There is no telemetry, external server or conversation-content collection in this project.

Desktop UI changes can affect detection or navigation. A visible status is an observation of the official UI, not a guarantee of a successful AI task. No automatic message submission is performed.

## License

A separate open-source license has not yet been selected. Public source visibility is not an open-source license.
