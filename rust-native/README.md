# ChatGPT Desktop Tabs — Rust alpha / 繁體中文

Version 0.6.0-alpha.8 is the current integrated native rail alpha on PC1. The Windows logon task starts it by default; the installed WPF binary and previous Rust releases remain available for rollback. No web runtime or .NET dependency is required.

## Build & test / 建置與測試

With a Windows Rust toolchain (GNU or MSVC with appropriate linker):

```powershell
cargo test --locked
cargo build --release --locked
.\target\release\chatgpt-desktop-tabs.exe --probe
.\target\release\chatgpt-desktop-tabs.exe --benchmark 10
.\target\release\chatgpt-desktop-tabs.exe --preview 15
.\target\release\chatgpt-desktop-tabs.exe --integrated-test 45
.\target\release\chatgpt-desktop-tabs.exe --live-preview 45
# After stopping the legacy rail only (not the official ChatGPT app):
.\target\release\chatgpt-desktop-tabs.exe --run
# Build the no-console executable for scheduled logon:
cargo build --release --locked --features gui
```

For public release builds, remap repository, toolchain/cache and user-profile paths using Rust's `--remap-path-prefix` compiler flag, then check the executable and ZIP for private path strings before publication. The portable ZIP contains only the GUI executable, `portable/Start-Tabs.cmd` and `portable/README.md`.

The probe and benchmark read the official window's accessibility metadata without invoking controls or moving focus. Output contains counts, version and timing, not conversation titles. The preview uses fictional tabs and closes automatically. It uses Win32/GDI as an isolated native rendering smoke test; Direct2D/DirectWrite and accessibility of the custom UI remain next-stage work.

## PC1 baseline / 實測基準 (2026-12-30)

| Metric | Rust alpha | Running WPF v0.5.6 |
| --- | --- | --- |
| Working set (steady samples) | 16.2–17.4 MiB (read-only scan) | 128.4–132.9 MiB |
| Private committed memory | 4.8–6.2 MiB | 270.2–273.0 MiB |
| Mock UI alone | 11.5 MiB working set | Not measured separately |
| Release executable | 0.34 MiB | Not compared |

8 scans over 42.7 seconds on official package 26.1218.14179.0: all recognized the sidebar (155 rows), all 13 saved tabs and current conversation, 619–1435 ms per scan. Legacy settings hash unchanged. First warm-up sample excluded from steady-state ranges. 11 Rust unit tests passed. GUI and scanner were measured separately, not an integrated application; these results do not prove production parity or absence of long-term leaks.

## alpha.2 integrated benchmark / 整合實測

45-second PC1 run (2026-12-30) with WPF still running: 15 successful scans, 15 verified safe title-bar gaps, 155 sidebar rows, all 13 saved-tab status observations, current conversation resolved on every scan. Mean scan latency 1341 ms. Integrated Rust working set 21.0–22.1 MiB; private committed memory 6.6–8.0 MiB. Concurrent WPF working set 152.2–161.7 MiB; private commit 398.8–408.3 MiB. Rust release executable 0.43 MiB before fixture-capture support. 18 unit tests passed, including 6 geometry tests and cross-thread mutex exclusion. Both duplicate isolated preview and real-overlay launch were blocked as expected. Existing WPF PID, official window PIDs, settings hash and logon action remained unchanged.

`--integrated-test` shows anonymized tab labels and live status only, in a separate non-activating window; `--live-preview` uses local saved titles, also read-only. Both exit automatically. `--overlay-test` is an opt-in, time-limited experimental overlay, sharing the production WPF session mutex. It will not open while WPF owns the lock. Its add/remove/theme changes are in-memory only; navigation requires a deliberate click and a fresh foreground/identity check, with no coordinate click fallback. Actual overlay interaction has not been tested while WPF remains active. This describes the historical alpha.2 isolated trial, before the alpha.3 logon switch.

## State / 設定

Reads existing `%LOCALAPPDATA%\ChatGPTWorkspaceNative\rail.json` if no Rust-specific state exists. `--run` saves user-initiated add/remove/theme changes to `rail-rust.json` using atomic replacement; no other mode persists changes. Corrupt state is an error, not permission to erase data.

## alpha.8 memory monitoring / 記憶體監測

Approximately 90 seconds of predominantly background sampling on the deployed alpha.8: working set 21.27–23.68 MiB, private memory 7.42–8.91 MiB, GDI objects stayed at 3, and average whole-machine CPU was approximately 0.21% (28 logical processors). No sustained increase was observed in this short test. It is not a long-duration leak test or a high-frequency foreground stress test. The official application runs separately.

## Scope / 進度

- Ported: validated state format, unique conversation identification, status tracker, adaptive polling policy, scroll model, version compatibility state machine.
- UI Automation: minimal sidebar metadata; status subtree snapshots only for uniquely matched saved tabs, with cache-only element mode. No element references escape a scan.
- Native mock UI: vector-like glyph preview, smooth wheel and horizontal wheel, overflow buttons, sample add/remove, theme.
- Integrated: worker-driven UIA snapshots, explicit current composer signals, DPI-aware safe-gap discovery, fixed status icon shapes, background polling, smooth wheel scrolling, session mutex shared with WPF, and guarded experimental navigation. The 45-second independent integrated test met the 50 MiB working-set target.
- Alpha.3: `--run` removes the test deadline, shares the legacy mutex, persists user edits separately, queues explicit actions during background polling, and logs overlay visibility and navigation confirmation. PC1 trial: 18 tests pass, 13 tabs detected, ~20–21 MiB working set, duplicate startup rejected. Legacy settings backed up and hash unchanged. Actual foreground placement verified via Win32: visible 1240 × 31 px rail, hidden when another app is foreground; 43 successful scans, 21.74 MiB working set, 7.12 MiB private commit in latest sample. End-to-end user interaction and visual inspection still require acceptance. At the time of that trial logon still started WPF.
- PC1 alpha.3 logon migration (2026-12-30): the existing task now starts the GUI-subsystem binary with `--run`, preserving its interactive user, 10-second logon delay, unlimited runtime, and ignore-new policy. Manual task start verified, duplicate task start kept the same PID, and direct duplicate launch exited with mutex protection. Working set 20.6–21.55 MiB, private commit 6.84–7.46 MiB. The separate CLI probe resolved 13/13 saved tabs. Actual GUI window exists; PC1 locked so it was hidden. No reboot or foreground interaction test in this migration. Original task XML and state backed up locally under `%LOCALAPPDATA%\ChatGPTWorkspaceNative\pre-rust-logon-*`; WPF binary and legacy settings unchanged.
- PC1 alpha.4 responsiveness migration (2026-12-30): cooperative cancellation of background scans on user actions, navigation dispatched before status scans, bounded deferral during recent input, foreground-only geometry reads, elapsed-time wheel animation without timer resets, smooth active icons, and retained verified placement on transient read errors (still age/frame checked). 20 tests passed; GUI scheduled task changed to alpha.4, 21.54 MiB working set at latest check. User-facing smoothness and foreground interaction are not yet measured. Alpha.3 executable and task XML are retained for rollback.
- Alpha.5–6: verified topmost placement, guarded navigation including a verified clickable-point fallback, pending/error indicators, and bounded local action timing logs without conversation content.
- Alpha.7: navigation returns independently of status/geometry scans; worker completion wakes the native UI immediately, and newer clicks cooperatively supersede older actions. A full background scan follows during idle time; normal adaptive polling and single-instance protection are retained. 21 tests passed. PC1 logon migration verified with one active Rust instance, 20.98 MiB working set and 6.90 MiB private commit in an early sample. Read-only background probe against official app 26.1218.14179.0 resolved 150 sidebar rows and all 13 saved-tab status snapshots in 597 ms. Native conversation-loading latency still depends on the official app; live switching measurements must be compared separately.
- Alpha.8: Windows foreground-event notifications restore the last verified rail geometry immediately when the official window and DPI still match. Background scans refresh geometry when the window has a valid frame; an unmeasured background scan no longer erases or extends a verified location. Expired or mismatched geometry stays hidden until revalidated. 22 tests passed; PC1 logon deployment verified, one instance, initial 19.83 MiB working set. Interactive PC1 focus probe (20 ms sampling): two observed focus returns showed the rail in the same sample, including one after a background interval exceeding 30 seconds; both departures hid the rail. A subsequent user tab click also confirmed navigation. Working set 22.07 MiB, private memory 6.98 MiB after the probe. Frame/DPI changes and expired geometry still require revalidation.
- Not yet production-ready: end-to-end navigation, persistence interaction verification, searchable picker, accessible controls, reduced-motion handling, settings menu, Direct2D/DirectWrite, long-duration leak/CPU testing. Existing 146 WPF checks are not claimed to have been ported.

繁中：PC1 的既有 Windows 登入排程已改為無 Console 的 Rust alpha.8，保留原本登入後 10 秒、無時間限制與單例保護。切換導航與背景狀態同步分離，降低前景等待；官方 App 本身的載入時間仍需實機測量。修改分頁寫入獨立 Rust 設定。若需回退，先停止該排程，將排程動作還原為備份 XML 所記錄的舊 WPF 執行檔與工作目錄，再啟動排程；不需移除 Rust 設定或關閉 ChatGPT 官方程式。
