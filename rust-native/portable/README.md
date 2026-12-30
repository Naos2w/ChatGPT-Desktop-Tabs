# ChatGPT Desktop Tabs — v0.6.0-alpha.8 (Windows x64 preview)

[Project and source](https://github.com/Naos2w/ChatGPT-Desktop-Tabs) · [繁體中文完整說明](https://github.com/Naos2w/ChatGPT-Desktop-Tabs/blob/main/README.zh-TW.md)

## English

1. Extract the entire ZIP to a folder on your Windows x64 computer. This is an unsigned preview, not an installer.
2. Open and sign in to the official ChatGPT desktop application.
3. Stop any older ChatGPT Desktop Tabs companion instance (not ChatGPT itself). Double-click **Start-Tabs.cmd**.
4. The rail follows the official foreground window. Click **+** to save the current conversation, a tab to switch, **×** to remove a shortcut, scroll over the rail to move horizontally, and **⋯** to toggle the theme.
5. Optional login startup: press Win+R, enter `shell:startup`, and create a shortcut to `Start-Tabs.cmd` there. If another existing scheduled task or startup entry launches a legacy rail, disable that entry first. Remove the shortcut to disable this startup method.
6. To exit, end only the `chatgpt-desktop-tabs.exe` process in Task Manager. Deleting this portable folder removes its executable; local saved tabs are retained independently in `%LOCALAPPDATA%\ChatGPTWorkspaceNative\rail-rust.json`.

No additional sign-in, .NET Runtime, or API key is required. The Rust preview shares single-instance protection with the legacy WPF version. The official app remains unmodified. Background status availability depends on the official accessibility interface. The WPF search picker, keyboard shortcuts, and complete settings menu are not yet available. Verify the ZIP SHA-256 against the checksum on the release page before use; do not bypass Windows security policies.

## 繁體中文

1. 將 ZIP 完整解壓縮至 Windows x64 電腦的資料夾。本版本為未簽章、免安裝的預覽版。
2. 開啟官方 ChatGPT 桌面版並登入。
3. 若有舊版分頁工具，請先關閉該輔助工具（不要關閉官方 ChatGPT），再雙擊 **Start-Tabs.cmd**。
4. 分頁列跟隨官方前景視窗。點 **+** 加入目前對話、點分頁切換、點 **×** 移除捷徑；在分頁列使用滾輪左右捲動，點 **⋯** 切換主題。
5. 選擇開機登入時啟動：按 Win+R，輸入 `shell:startup`，在該資料夾建立 `Start-Tabs.cmd` 的捷徑。若已有舊版登入排程或啟動項目，先停用該項目。移除捷徑即可取消此啟動方式。
6. 如需結束，使用工作管理員只結束 `chatgpt-desktop-tabs.exe`。刪除免安裝資料夾即可移除執行檔；本機分頁設定獨立儲存在 `%LOCALAPPDATA%\ChatGPTWorkspaceNative\rail-rust.json`。

不需額外登入、.NET Runtime 或 API Key。不修改官方程式；Rust 與舊版 WPF 共用單例保護。背景狀態取決於官方無障礙介面可取得的資訊。WPF 搜尋選擇器、鍵盤快捷鍵和完整設定選單尚未移植。使用前請核對 Release 提供的 ZIP SHA-256，不要繞過 Windows 安全性政策。

Independent companion / 非官方獨立輔助工具。Not affiliated with OpenAI. 未受 OpenAI 贊助或背書。
