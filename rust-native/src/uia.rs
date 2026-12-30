//! Read-only UIA probe. Live element references are confined to this scan;
//! only detached metadata is returned across the UI/worker boundary.
use chatgpt_desktop_tabs::geometry::{safe_slot, Control, Kind, Rect};
use chatgpt_desktop_tabs::{current_key, package_version, ChatKey, Evidence, Observation, Row};
use std::{collections::HashMap, time::Instant};
use windows::{
    core::{Result, VARIANT},
    Win32::{
        Foundation::{HWND, POINT},
        System::Com::{
            CoCreateInstance, CoInitializeEx, CoUninitialize, CLSCTX_INPROC_SERVER,
            COINIT_MULTITHREADED,
        },
        UI::Accessibility::*,
    },
};
use windows_sys::Win32::UI::{
    HiDpi::GetDpiForWindow,
    WindowsAndMessaging::{GetWindowRect, IsIconic, IsWindow},
};
use windows_sys::Win32::{
    Foundation::{CloseHandle, BOOL, HWND as RawHwnd, LPARAM},
    System::Threading::{
        OpenProcess, QueryFullProcessImageNameW, PROCESS_QUERY_LIMITED_INFORMATION,
    },
    UI::WindowsAndMessaging::{
        EnumWindows, GetForegroundWindow, GetWindowThreadProcessId, IsWindowVisible,
    },
};

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Target {
    pub hwnd: isize,
    pub pid: u32,
    pub version: String,
}
pub fn targets() -> Vec<Target> {
    unsafe extern "system" fn visit(hwnd: RawHwnd, arg: LPARAM) -> BOOL {
        if IsWindowVisible(hwnd) == 0 {
            return 1;
        }
        let mut pid = 0;
        GetWindowThreadProcessId(hwnd, &mut pid);
        let handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if handle.is_null() {
            return 1;
        }
        let mut path = vec![0u16; 2048];
        let mut n = path.len() as u32;
        let ok = QueryFullProcessImageNameW(handle, 0, path.as_mut_ptr(), &mut n);
        CloseHandle(handle);
        if ok != 0 {
            let path = String::from_utf16_lossy(&path[..n as usize]);
            if path.rsplit(['\\', '/']).next().is_some_and(|name| {
                name.eq_ignore_ascii_case("ChatGPT.exe") || name.eq_ignore_ascii_case("Codex.exe")
            }) {
                if let Some(version) = package_version(&path) {
                    let out = &mut *(arg as *mut Vec<Target>);
                    out.push(Target {
                        hwnd: hwnd as isize,
                        pid,
                        version,
                    });
                }
            }
        }
        1
    }
    let mut out = Vec::new();
    unsafe {
        EnumWindows(Some(visit), &mut out as *mut _ as LPARAM);
    };
    out
}
pub fn target() -> Option<Target> {
    let list = targets();
    let fg = unsafe { GetForegroundWindow() } as isize;
    list.iter()
        .find(|t| t.hwnd == fg)
        .cloned()
        .or_else(|| (list.len() == 1).then(|| list[0].clone()))
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Placement {
    pub frame: Rect,
    pub slot: Rect,
    pub dpi: u32,
}
pub fn frame(target: &Target) -> Option<(Rect, u32)> {
    unsafe {
        let h = target.hwnd as RawHwnd;
        let mut pid = 0;
        GetWindowThreadProcessId(h, &mut pid);
        if pid != target.pid || IsWindow(h) == 0 || IsIconic(h) != 0 || IsWindowVisible(h) == 0 {
            return None;
        }
        let mut r: windows_sys::Win32::Foundation::RECT = std::mem::zeroed();
        if GetWindowRect(h, &mut r) == 0 {
            return None;
        }
        let dpi = GetDpiForWindow(h);
        let rect = Rect {
            left: r.left,
            top: r.top,
            right: r.right,
            bottom: r.bottom,
        };
        (rect.valid() && dpi > 0).then_some((rect, dpi))
    }
}
pub fn foreground(target: &Target) -> bool {
    (unsafe { GetForegroundWindow() as isize == target.hwnd }) && frame(target).is_some()
}
pub struct Snapshot {
    pub rows: Vec<Row>,
    pub current: Option<ChatKey>,
    pub observations: HashMap<ChatKey, Observation>,
    pub elapsed_ms: u128,
    pub marked_scans: usize,
    pub placement: Option<Placement>,
    pub invoked: bool,
}
struct Com;
impl Com {
    fn init() -> Result<Self> {
        unsafe {
            CoInitializeEx(None, COINIT_MULTITHREADED).ok()?;
            Ok(Self)
        }
    }
}
impl Drop for Com {
    fn drop(&mut self) {
        unsafe {
            CoUninitialize();
        }
    }
}
fn token(s: &str, t: &str) -> bool {
    s.split_whitespace().any(|x| x == t)
}
fn evidence(name: &str) -> Option<Evidence> {
    for (items, e) in [
        (
            &[
                "處理中",
                "執行中",
                "進行中",
                "正在處理",
                "Processing",
                "Running",
                "In progress",
                "Working",
                "Generating",
            ][..],
            Evidence::Running,
        ),
        (
            &["已完成", "Completed", "Finished"][..],
            Evidence::Completed,
        ),
        (
            &[
                "等待核准",
                "需要核准",
                "需要注意",
                "Awaiting approval",
                "Needs attention",
                "Waiting for approval",
            ][..],
            Evidence::Attention,
        ),
        (
            &["執行失敗", "發生錯誤", "Failed", "Error"][..],
            Evidence::Error,
        ),
        (&["未讀", "Unread"][..], Evidence::Unread),
    ] {
        if items.iter().any(|it| it.eq_ignore_ascii_case(name)) {
            return Some(e);
        }
    }
    None
}
fn priority(e: Evidence) -> u8 {
    match e {
        Evidence::Running => 7,
        Evidence::Error => 6,
        Evidence::Attention => 5,
        Evidence::Completed => 4,
        Evidence::Unread => 3,
        Evidence::Ready => 2,
        Evidence::NoMarker => 1,
    }
}
fn merge(o: &mut Observation, e: Evidence) {
    o.unread |= e == Evidence::Unread;
    if priority(e) > priority(o.evidence) {
        o.evidence = e;
    }
}
unsafe fn find(
    automation: &IUIAutomation,
    root: &IUIAutomationElement,
    id: &str,
) -> Result<IUIAutomationElement> {
    let c = automation.CreatePropertyCondition(UIA_AutomationIdPropertyId, &VARIANT::from(id))?;
    if let Ok(found) = root.FindFirst(TreeScope_Descendants, &c) {
        return Ok(found);
    }
    raw_top(automation, root, "app-shell-left-panel")
}
unsafe fn raw_top(
    a: &IUIAutomation,
    root: &IUIAutomationElement,
    token_name: &str,
) -> Result<IUIAutomationElement> {
    let max_y = root.CurrentBoundingRectangle()?.top + 150;
    let walker = a.RawViewWalker()?;
    unsafe fn visit(
        walker: &IUIAutomationTreeWalker,
        e: &IUIAutomationElement,
        name: &str,
        max_y: i32,
        depth: u32,
    ) -> Option<IUIAutomationElement> {
        if depth > 24 {
            return None;
        }
        if e.CurrentClassName()
            .ok()
            .is_some_and(|c| token(&c.to_string(), name))
        {
            return Some(e.clone());
        }
        if e.CurrentBoundingRectangle()
            .ok()
            .is_some_and(|r| r.bottom > r.top && r.top > max_y)
        {
            return None;
        }
        let mut child = walker.GetFirstChildElement(e);
        while let Ok(c) = child {
            if let Some(found) = visit(walker, &c, name, max_y, depth + 1) {
                return Some(found);
            }
            child = walker.GetNextSiblingElement(&c);
        }
        None
    }
    visit(&walker, root, token_name, max_y, 0).ok_or_else(|| {
        windows::core::Error::new(
            windows::core::HRESULT(0x80004005u32 as i32),
            "Raw view control not found",
        )
    })
}
unsafe fn scan_marker(
    el: &IUIAutomationElement,
    parent: &str,
    o: &mut Observation,
    depth: u32,
) -> Result<()> {
    if depth > 30 {
        return Ok(());
    }
    let kind = el.CachedControlType()?;
    let cls = el.CachedClassName()?.to_string();
    if kind == UIA_StatusBarControlTypeId
        || (kind == UIA_TextControlTypeId && token(parent, "sr-only"))
    {
        if let Some(e) = evidence(&el.CachedName()?.to_string()) {
            if kind == UIA_StatusBarControlTypeId || e == Evidence::Unread {
                merge(o, e);
            }
        }
    }
    if let Ok(children) = el.GetCachedChildren() {
        for i in 0..children.Length()? {
            scan_marker(&children.GetElement(i)?, &cls, o, depth + 1)?;
        }
    }
    Ok(())
}
// A deliberate tab click may use the same verified clickable-point fallback as
// the legacy rail. Do not move the user's cursor after they leave the rail.
unsafe fn click_verified(
    a: &IUIAutomation,
    target: &Target,
    item: &IUIAutomationElement,
    key: &ChatKey,
) -> Result<bool> {
    use windows_sys::Win32::{
        Foundation::POINT as RawPoint,
        UI::{Input::KeyboardAndMouse::*, WindowsAndMessaging::*},
    };
    if !foreground(target)
        || item.CurrentIsOffscreen()?.as_bool()
        || !item.CurrentIsEnabled()?.as_bool()
        || item.CurrentName()?.to_string() != key.title
    {
        return Ok(false);
    }
    let mut point = POINT::default();
    if !item.GetClickablePoint(&mut point)?.as_bool() {
        return Ok(false);
    }
    let walker = a.RawViewWalker()?;
    let mut hit = a.ElementFromPoint(point)?;
    let mut matched = false;
    for _ in 0..10 {
        if a.CompareElements(&hit, item)?.as_bool() {
            matched = true;
            break;
        }
        let ty = hit.CurrentControlType()?;
        if ty == UIA_ButtonControlTypeId
            || ty == UIA_HyperlinkControlTypeId
            || ty == UIA_MenuItemControlTypeId
        {
            return Ok(false);
        }
        hit = walker.GetParentElement(&hit)?;
    }
    if !matched || !foreground(target) {
        return Ok(false);
    }
    let mut cursor = RawPoint { x: 0, y: 0 };
    if GetCursorPos(&mut cursor) == 0 {
        return Ok(false);
    }
    let mut pid = 0;
    GetWindowThreadProcessId(WindowFromPoint(cursor), &mut pid);
    if pid != std::process::id() {
        return Ok(false);
    }
    let x = GetSystemMetrics(SM_XVIRTUALSCREEN);
    let y = GetSystemMetrics(SM_YVIRTUALSCREEN);
    let w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
    let h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
    if w < 2 || h < 2 {
        return Ok(false);
    }
    let normalize = |px: i32, py: i32| -> Option<(i32, i32)> {
        if px < x || py < y || px >= x + w || py >= y + h {
            return None;
        }
        Some((
            ((px - x) as f64 * 65535.0 / (w - 1) as f64).round() as i32,
            ((py - y) as f64 * 65535.0 / (h - 1) as f64).round() as i32,
        ))
    };
    let Some((dx, dy)) = normalize(point.x, point.y) else {
        return Ok(false);
    };
    let Some((rx, ry)) = normalize(cursor.x, cursor.y) else {
        return Ok(false);
    };
    // Confirm the physical destination is still the official process, not an overlay.
    let mut dest_pid = 0;
    GetWindowThreadProcessId(
        WindowFromPoint(RawPoint {
            x: point.x,
            y: point.y,
        }),
        &mut dest_pid,
    );
    if dest_pid != target.pid || !foreground(target) {
        return Ok(false);
    }
    let input = |dx, dy, flags| INPUT {
        r#type: INPUT_MOUSE,
        Anonymous: INPUT_0 {
            mi: MOUSEINPUT {
                dx,
                dy,
                mouseData: 0,
                dwFlags: flags,
                time: 0,
                dwExtraInfo: 0,
            },
        },
    };
    let move_flags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
    let inputs = [
        input(dx, dy, move_flags),
        input(0, 0, MOUSEEVENTF_LEFTDOWN),
        input(0, 0, MOUSEEVENTF_LEFTUP),
        input(rx, ry, move_flags),
    ];
    Ok(SendInput(
        inputs.len() as u32,
        inputs.as_ptr(),
        std::mem::size_of::<INPUT>() as i32,
    ) == inputs.len() as u32)
}
pub fn read(target: &Target, wanted: &[ChatKey]) -> Result<Snapshot> {
    read_live(target, wanted, false, None, None)
}
pub fn read_live(
    target: &Target,
    wanted: &[ChatKey],
    measure: bool,
    invoke: Option<&ChatKey>,
    cancel: Option<&std::sync::atomic::AtomicBool>,
) -> Result<Snapshot> {
    let started = Instant::now();
    let checkpoint = || -> Result<()> {
        if cancel.is_some_and(|c| c.load(std::sync::atomic::Ordering::Relaxed)) {
            return Err(windows::core::Error::new(
                windows::core::HRESULT(0x800704C7u32 as i32),
                "Background scan superseded",
            ));
        }
        Ok(())
    };
    checkpoint()?;
    let before = frame(target);
    if invoke.is_some() && !foreground(target) {
        return Err(windows::core::Error::new(
            windows::core::HRESULT(0x80004005u32 as i32),
            "Target not foreground",
        ));
    }
    let _com = Com::init()?;
    unsafe {
        let automation: IUIAutomation =
            CoCreateInstance(&CUIAutomation, None, CLSCTX_INPROC_SERVER)?;
        let root = automation.ElementFromHandle(HWND(target.hwnd as *mut _))?;
        let sidebar = find(&automation, &root, "app-shell-sidebar").map_err(|e| {
            eprintln!("sidebar lookup failed: {e}");
            e
        })?;
        checkpoint()?;
        let condition = automation.CreatePropertyCondition(
            UIA_ControlTypePropertyId,
            &VARIANT::from(UIA_ButtonControlTypeId.0),
        )?;
        let cache = automation.CreateCacheRequest()?;
        cache.SetTreeScope(TreeScope_Element)?;
        for p in [
            UIA_NamePropertyId,
            UIA_ClassNamePropertyId,
            UIA_IsEnabledPropertyId,
            UIA_IsOffscreenPropertyId,
        ] {
            cache.AddProperty(p)?;
        }
        cache.SetTreeFilter(&automation.RawViewCondition()?)?;
        let all = sidebar
            .FindAllBuildCache(TreeScope_Descendants, &condition, &cache)
            .map_err(|e| {
                eprintln!("sidebar row discovery failed: {e}");
                e
            })?;
        let mut rows = Vec::new();
        let mut refs = Vec::new();
        let mut section = String::new();
        for i in 0..all.Length()? {
            let item = all.GetElement(i)?;
            let cls = item.CachedClassName()?.to_string();
            let name = item.CachedName()?.to_string();
            if token(&cls, "group/section-toggle") {
                section = name;
                continue;
            }
            if !token(&cls, "sidebar-item")
                || !cls.contains("app-action-sidebar-thread-selected")
                || !item.CachedIsEnabled()?.as_bool()
                || name.trim().is_empty()
            {
                continue;
            }
            let key = ChatKey {
                title: name,
                section: section.clone(),
            };
            rows.push(Row {
                key: key.clone(),
                selected: token(&cls, "[--color-text:var(--color-text-emphasis)]"),
                visible: !item.CachedIsOffscreen()?.as_bool(),
            });
            if wanted.contains(&key) {
                refs.push((key, item));
            }
        }
        drop(all);
        checkpoint()?;
        // Navigation is a short transaction; the periodic scan owns status and geometry.
        if let Some(wanted_key) = invoke {
            let mut invoked = false;
            let original = read_header(&automation, &root, &rows).ok().flatten();
            let mut current = original.clone();
            if rows
                .iter()
                .filter(|r| r.key.title == wanted_key.title)
                .count()
                == 1
            {
                if let Some((key, item)) = refs.iter().find(|(k, _)| k == wanted_key) {
                    if original.as_ref() == Some(key) {
                        invoked = true;
                    } else if foreground(target)
                        && item.CurrentIsEnabled()?.as_bool()
                        && item.CurrentName()?.to_string() == key.title
                    {
                        checkpoint()?;
                        if let Ok(pattern) = item
                            .GetCurrentPatternAs::<IUIAutomationInvokePattern>(UIA_InvokePatternId)
                        {
                            if foreground(target) {
                                checkpoint()?;
                                invoked = pattern.Invoke().is_ok();
                            }
                        }
                        // Never treat pre-navigation selection flags as header confirmation.
                        for row in &mut rows {
                            row.selected = false;
                        }
                        if invoked {
                            for delay in [0, 50, 100, 150, 200, 250] {
                                if delay != 0 {
                                    std::thread::sleep(std::time::Duration::from_millis(delay));
                                }
                                checkpoint()?;
                                if !foreground(target) {
                                    current = None;
                                    break;
                                }
                                current = read_header(&automation, &root, &rows).ok().flatten();
                                if current.as_ref() == Some(key)
                                    || (current.is_some() && current != original)
                                {
                                    break;
                                }
                            }
                        } else {
                            current = read_header(&automation, &root, &rows).ok().flatten();
                        }
                        // Fall back only if the old header remains verified; a slow or
                        // ambiguous header is not permission to click another control.
                        if original.is_some() && current == original && foreground(target) {
                            checkpoint()?;
                            if item.CurrentIsOffscreen().ok().is_some_and(|v| v.as_bool()) {
                                if let Ok(pattern) = item
                                    .GetCurrentPatternAs::<IUIAutomationScrollItemPattern>(
                                        UIA_ScrollItemPatternId,
                                    )
                                {
                                    let _ = pattern.ScrollIntoView();
                                }
                            }
                            checkpoint()?;
                            if click_verified(&automation, target, item, key).unwrap_or(false) {
                                invoked = true;
                                for delay in [0, 50, 100, 150] {
                                    if delay != 0 {
                                        std::thread::sleep(std::time::Duration::from_millis(delay));
                                    }
                                    checkpoint()?;
                                    if !foreground(target) {
                                        current = None;
                                        break;
                                    }
                                    current = read_header(&automation, &root, &rows).ok().flatten();
                                    if current.as_ref() == Some(key)
                                        || (current.is_some() && current != original)
                                    {
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            return Ok(Snapshot {
                rows,
                current,
                observations: HashMap::new(),
                marked_scans: 0,
                placement: None,
                invoked,
                elapsed_ms: started.elapsed().as_millis(),
            });
        }
        let mut observations = HashMap::new();
        let markers = automation.CreateCacheRequest()?;
        markers.SetTreeScope(TreeScope_Subtree)?;
        markers.SetTreeFilter(&automation.RawViewCondition()?)?;
        markers.SetAutomationElementMode(AutomationElementMode_None)?;
        for p in [
            UIA_NamePropertyId,
            UIA_ClassNamePropertyId,
            UIA_ControlTypePropertyId,
        ] {
            markers.AddProperty(p)?;
        }
        let mut marked_scans = 0;
        for (key, item) in refs {
            checkpoint()?;
            if rows.iter().filter(|r| r.key == key).count() != 1 {
                continue;
            }
            if let Ok(cached) = item.BuildUpdatedCache(&markers) {
                let mut observation = Observation {
                    evidence: Evidence::NoMarker,
                    unread: false,
                };
                if scan_marker(&cached, "", &mut observation, 0).is_ok() {
                    observations.insert(key, observation);
                    marked_scans += 1;
                }
            }
        }
        // A selected row alone is not sufficient until the header is verified.
        // This alpha only returns an identity when the visible header agrees.
        checkpoint()?;
        let current = read_header(&automation, &root, &rows).ok().flatten();
        if let Some(key) = current.as_ref() {
            if observations.contains_key(key) {
                if let Ok(Some(e)) = composer(&automation, &root) {
                    if read_header(&automation, &root, &rows)
                        .ok()
                        .flatten()
                        .as_ref()
                        == Some(key)
                    {
                        if let Some(o) = observations.get_mut(key) {
                            if e == Evidence::Running || o.evidence == Evidence::NoMarker {
                                merge(o, e);
                            }
                        }
                    }
                }
            }
        }
        checkpoint()?;
        let placement = if measure {
            before.and_then(|(frame0, dpi)| {
                let rect = measure_slot(&automation, &root, dpi).ok().flatten()?;
                (frame(target) == Some((frame0, dpi))
                    && rect.left >= frame0.left
                    && rect.right <= frame0.right
                    && rect.top >= frame0.top
                    && rect.bottom <= frame0.bottom)
                    .then_some(Placement {
                        frame: frame0,
                        slot: rect,
                        dpi,
                    })
            })
        } else {
            None
        };
        Ok(Snapshot {
            rows,
            current,
            observations,
            marked_scans,
            placement,
            invoked: false,
            elapsed_ms: started.elapsed().as_millis(),
        })
    }
}
unsafe fn read_header(
    a: &IUIAutomation,
    root: &IUIAutomationElement,
    rows: &[Row],
) -> Result<Option<ChatKey>> {
    // Find the exact header class token using UIA's substring condition, then verify it.
    let cls = a.CreatePropertyConditionEx(
        UIA_ClassNamePropertyId,
        &VARIANT::from("shell-header-controls"),
        PropertyConditionFlags_MatchSubstring,
    )?;
    let header = root
        .FindFirst(TreeScope_Descendants, &cls)
        .or_else(|_| raw_top(a, root, "shell-header-controls"))?;
    if !token(
        &header.CurrentClassName()?.to_string(),
        "shell-header-controls",
    ) {
        return Ok(None);
    }
    let text = a.CreatePropertyCondition(
        UIA_ControlTypePropertyId,
        &VARIANT::from(UIA_TextControlTypeId.0),
    )?;
    let button = a.CreatePropertyCondition(
        UIA_ControlTypePropertyId,
        &VARIANT::from(UIA_ButtonControlTypeId.0),
    )?;
    let condition = a.CreateOrCondition(&text, &button)?;
    let cache = a.CreateCacheRequest()?;
    cache.SetAutomationElementMode(AutomationElementMode_None)?;
    for p in [
        UIA_NamePropertyId,
        UIA_ClassNamePropertyId,
        UIA_ControlTypePropertyId,
        UIA_IsOffscreenPropertyId,
    ] {
        cache.AddProperty(p)?;
    }
    let all = header.FindAllBuildCache(TreeScope_Descendants, &condition, &cache)?;
    let mut matches = std::collections::HashSet::new();
    let mut has_title = false;
    for i in 0..all.Length()? {
        let el = all.GetElement(i)?;
        if el.CachedIsOffscreen()?.as_bool() {
            continue;
        }
        let cls = el.CachedClassName()?.to_string();
        let kind = el.CachedControlType()?;
        if kind != UIA_TextControlTypeId
            && !(token(&cls, "conversation-header-control")
                && token(&cls, "text-conversation-title"))
        {
            continue;
        }
        let name = el.CachedName()?.to_string();
        if name.trim().is_empty() {
            continue;
        }
        has_title = true;
        if rows.iter().any(|r| r.key.title == name) {
            matches.insert(name);
        }
    }
    if matches.len() > 1 {
        return Ok(None);
    }
    let title = matches.iter().next().map(String::as_str);
    Ok(current_key(rows, title, !has_title))
}
unsafe fn composer(a: &IUIAutomation, root: &IUIAutomationElement) -> Result<Option<Evidence>> {
    let cls = a.CreatePropertyConditionEx(
        UIA_ClassNamePropertyId,
        &VARIANT::from("bg-composer-primary"),
        PropertyConditionFlags_MatchSubstring,
    )?;
    // Limit lookup to the composer class, then validate each exact control.
    let all = root.FindAll(TreeScope_Descendants, &cls)?;
    let mut found = None;
    for i in 0..all.Length()? {
        let e = all.GetElement(i)?;
        if e.CurrentControlType()? != UIA_ButtonControlTypeId
            || e.CurrentIsOffscreen()?.as_bool()
            || !e.CurrentIsEnabled()?.as_bool()
            || !token(&e.CurrentClassName()?.to_string(), "bg-composer-primary")
        {
            continue;
        }
        let name = e.CurrentName()?.to_string();
        let v = if [
            "停止回覆",
            "停止生成",
            "停止產生",
            "停止回答",
            "停止回應",
            "停止執行",
            "Stop generating",
            "Stop response",
            "Stop",
        ]
        .iter()
        .any(|x| x.eq_ignore_ascii_case(&name))
        {
            Some(Evidence::Running)
        } else if [
            "開始語音對話",
            "Start voice conversation",
            "Start voice mode",
            "傳送訊息",
            "Send message",
        ]
        .iter()
        .any(|x| x.eq_ignore_ascii_case(&name))
        {
            Some(Evidence::Ready)
        } else {
            None
        };
        if let Some(v) = v {
            if found.is_some_and(|old| old != v) {
                return Ok(None);
            }
            found = Some(v);
        }
    }
    Ok(found)
}
unsafe fn measure_slot(
    a: &IUIAutomation,
    root: &IUIAutomationElement,
    dpi: u32,
) -> Result<Option<Rect>> {
    let r = root.CurrentBoundingRectangle()?;
    let root_rect = Rect {
        left: r.left,
        top: r.top,
        right: r.right,
        bottom: r.bottom,
    };
    let max_y = r.top + ((55 * dpi + 95) / 96) as i32;
    let walker = a.RawViewWalker()?;
    let mut controls = Vec::new();
    let mut visits = 0;
    unsafe fn visit(
        w: &IUIAutomationTreeWalker,
        e: &IUIAutomationElement,
        max_y: i32,
        depth: usize,
        visits: &mut usize,
        out: &mut Vec<Control>,
    ) -> Result<()> {
        *visits += 1;
        if depth > 24 || *visits > 1200 {
            return Err(windows::core::Error::new(
                windows::core::HRESULT(0x80004005u32 as i32),
                "Title bar traversal limit",
            ));
        }
        let r = e.CurrentBoundingRectangle()?;
        let rect = Rect {
            left: r.left,
            top: r.top,
            right: r.right,
            bottom: r.bottom,
        };
        if rect.valid() && rect.top > max_y {
            return Ok(());
        }
        let cls = e.CurrentClassName()?.to_string();
        if token(&cls, "app-shell-left-panel") {
            return Ok(());
        }
        let k = e.CurrentControlType()?;
        let kind = if k == UIA_MenuBarControlTypeId {
            Some(Kind::Menu)
        } else if cls == "ChromeNodeCaptionButton" {
            Some(Kind::Caption)
        } else if [
            UIA_ButtonControlTypeId,
            UIA_HyperlinkControlTypeId,
            UIA_MenuItemControlTypeId,
        ]
        .contains(&k)
        {
            Some(Kind::Action)
        } else {
            None
        };
        if let Some(kind) = kind {
            if !e.CurrentIsOffscreen()?.as_bool() && rect.valid() {
                out.push(Control { kind, rect });
            }
            return Ok(());
        }
        let mut child = w.GetFirstChildElement(e);
        while let Ok(c) = child {
            visit(w, &c, max_y, depth + 1, visits, out)?;
            child = w.GetNextSiblingElement(&c);
        }
        Ok(())
    }
    visit(&walker, root, max_y, 0, &mut visits, &mut controls)?;
    Ok(safe_slot(root_rect, &controls, dpi))
}
