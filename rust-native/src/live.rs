//! Integrated alpha rail. Preview and real overlay share rendering, but previews
//! are read-only and use a separate session mutex; the real overlay shares WPF's.
use crate::uia::{self, Placement, Snapshot, Target};
use chatgpt_desktop_tabs::{
    data_dir, poll_due, ChatKey, Compatibility, RailState, Scroll, Status, Tracker,
};
use std::{
    io,
    ptr::{null, null_mut},
    sync::{
        mpsc::{self, Receiver, SyncSender},
        Mutex, OnceLock,
    },
    thread,
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::*,
    Graphics::Gdi::*,
    System::{
        LibraryLoader::GetModuleHandleW,
        Threading::{CreateMutexW, ReleaseMutex, WaitForSingleObject},
    },
    UI::{
        Accessibility::{SetWinEventHook, UnhookWinEvent, HWINEVENTHOOK},
        HiDpi::{SetProcessDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2},
        WindowsAndMessaging::*,
    },
};

struct Instance(HANDLE);
impl Instance {
    fn acquire(name: &str) -> io::Result<Self> {
        unsafe {
            let h = CreateMutexW(null(), 0, wide(name).as_ptr());
            if h.is_null() {
                return Err(io::Error::last_os_error());
            }
            let result = WaitForSingleObject(h, 0);
            if result != WAIT_OBJECT_0 && result != WAIT_ABANDONED {
                CloseHandle(h);
                return Err(io::Error::other(
                    "Another tab rail is already running; no window opened",
                ));
            }
            Ok(Self(h))
        }
    }
}
impl Drop for Instance {
    fn drop(&mut self) {
        unsafe {
            ReleaseMutex(self.0);
            CloseHandle(self.0);
        }
    }
}
#[derive(Clone)]
enum Action {
    Poll,
    Add(Target),
    Navigate(ChatKey, Target),
}
struct Request {
    keys: Vec<ChatKey>,
    action: Action,
    measure: bool,
}
struct Response {
    target: Option<Target>,
    result: Result<Snapshot, String>,
    action: Action,
}
fn worker(rx: Receiver<Request>, tx: mpsc::Sender<Response>) {
    while let Ok(req) = rx.recv() {
        let target = match &req.action {
            Action::Navigate(_, expected) if uia::foreground(expected) => Some(expected.clone()),
            _ => uia::target(),
        };
        let result = match (&target, &req.action) {
            (Some(t), Action::Navigate(key, expected)) if t == expected && uia::foreground(t) => {
                uia::read_live(t, &req.keys, false, Some(key), Some(&CANCEL_POLL))
                    .map_err(|e| format!("{e}"))
            }
            (Some(_), Action::Navigate(..)) => {
                Err("Target changed; navigation not attempted".into())
            }
            (Some(t), Action::Add(expected)) if t != expected || !uia::foreground(t) => {
                Err("Target changed; add not attempted".into())
            }
            (Some(t), _) => uia::read_live(
                t,
                &req.keys,
                req.measure && uia::frame(t).is_some(),
                None,
                matches!(req.action, Action::Poll).then_some(&CANCEL_POLL),
            )
            .map_err(|e| format!("{e}")),
            _ => Err("No unique official window".into()),
        };
        if tx
            .send(Response {
                target,
                result,
                action: req.action,
            })
            .is_err()
        {
            break;
        }
        let hwnd = WAKE_HWND.load(std::sync::atomic::Ordering::Acquire) as HWND;
        if !hwnd.is_null() {
            unsafe {
                PostMessageW(hwnd, WM_WORKER_READY, 0, 0);
            }
        }
    }
}
struct Model {
    state: RailState,
    tracker: Tracker,
    current: Option<ChatKey>,
    target: Option<Target>,
    placement: Option<(Placement, Instant)>,
    compatibility: Compatibility,
    scroll: Scroll,
    animation_clock: Option<Instant>,
    start: Instant,
    timeout: Option<Duration>,
    persist: bool,
    queued: Option<Action>,
    last_request: Instant,
    was_foreground: bool,
    rx: Receiver<Response>,
    tx: SyncSender<Request>,
    busy: bool,
    overlay: bool,
    fixture_labels: bool,
    fixture_capture: Option<std::path::PathBuf>,
    visible: bool,
    last_visual: Vec<(Status, bool)>,
    last_slot: Option<chatgpt_desktop_tabs::geometry::Rect>,
    last_z_order_attempt: Option<Instant>,
    scan_count: u32,
    good_slots: u32,
    observations: usize,
    total_ms: u128,
    sync_after_nav: bool,
    pending_nav: Option<(ChatKey, Instant)>,
    requested_nav: Option<(ChatKey, Instant)>,
    failed_nav: Option<(ChatKey, Instant)>,
    notice: String,
}
static MODEL: OnceLock<Mutex<Model>> = OnceLock::new();
const WM_WORKER_READY: u32 = WM_APP + 1;
const WM_FOREGROUND_CHANGED: u32 = WM_APP + 2;
unsafe extern "system" fn foreground_changed(
    _: HWINEVENTHOOK,
    _: u32,
    _: HWND,
    _: i32,
    _: i32,
    _: u32,
    _: u32,
) {
    let hwnd = WAKE_HWND.load(std::sync::atomic::Ordering::Acquire) as HWND;
    if !hwnd.is_null() {
        PostMessageW(hwnd, WM_FOREGROUND_CHANGED, 0, 0);
    }
}
fn refresh_placement(
    cached: Option<(Placement, Instant)>,
    measured: Option<Placement>,
    foreground: bool,
    now: Instant,
) -> Option<(Placement, Instant)> {
    match measured {
        Some(p) => Some((p, now)),
        None if foreground => None,
        None => cached,
    }
}
fn verified_slot(
    cached: Option<(Placement, Instant)>,
    frame: Option<(chatgpt_desktop_tabs::geometry::Rect, u32)>,
    now: Instant,
) -> Option<chatgpt_desktop_tabs::geometry::Rect> {
    cached
        .filter(|(p, at)| {
            frame == Some((p.frame, p.dpi))
                && now.saturating_duration_since(*at) < Duration::from_secs(12)
        })
        .map(|(p, _)| p.slot)
}
static WAKE_HWND: std::sync::atomic::AtomicIsize = std::sync::atomic::AtomicIsize::new(0);
static CANCEL_POLL: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
const TAB: i32 = 178;
const GUTTER: i32 = 108;
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(Some(0)).collect()
}
fn rgb(r: u32, g: u32, b: u32) -> u32 {
    r | (g << 8) | (b << 16)
}
fn recent_input() -> bool {
    use windows_sys::Win32::{
        System::SystemInformation::GetTickCount,
        UI::Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO},
    };
    unsafe {
        let mut info = LASTINPUTINFO {
            cbSize: std::mem::size_of::<LASTINPUTINFO>() as u32,
            dwTime: 0,
        };
        GetLastInputInfo(&mut info) != 0 && GetTickCount().wrapping_sub(info.dwTime) < 350
    }
}
fn action_trace(event: &str) {
    use std::io::Write;
    if let Ok(dir) = data_dir() {
        let path = dir.join("rail-rust-actions.log");
        let trim = std::fs::metadata(&path).is_ok_and(|m| m.len() > 65536);
        if let Ok(mut out) = std::fs::OpenOptions::new()
            .create(true)
            .write(true)
            .append(!trim)
            .truncate(trim)
            .open(path)
        {
            let now = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap_or_default()
                .as_millis();
            let _ = writeln!(out, "{now} {event}");
        }
    }
}
fn nav_sync_due(
    pending: bool,
    busy: bool,
    quiet: bool,
    scrolling: bool,
    elapsed: Duration,
) -> bool {
    pending && !busy && quiet && !scrolling && elapsed >= Duration::from_millis(350)
}
fn max_scroll(m: &Model, w: i32) -> f64 {
    (m.state.tabs.len() as i32 * TAB - (w - GUTTER).max(0)).max(0) as f64
}
impl Model {
    fn request(&mut self, action: Action) -> bool {
        if self.busy {
            if !matches!(action, Action::Poll) {
                self.queued = Some(action);
                CANCEL_POLL.store(true, std::sync::atomic::Ordering::Relaxed);
            }
            return false;
        }
        CANCEL_POLL.store(false, std::sync::atomic::Ordering::Relaxed);
        let poll = matches!(action, Action::Poll);
        if self
            .tx
            .try_send(Request {
                keys: self.state.tabs.clone(),
                action,
                measure: true,
            })
            .is_ok()
        {
            self.busy = true;
            if poll {
                self.sync_after_nav = false;
            }
            self.last_request = Instant::now();
            true
        } else {
            false
        }
    }
    fn save(&mut self) {
        if self.persist {
            if let Err(e) = data_dir().and_then(|dir| self.state.save_isolated(&dir)) {
                self.notice = "設定儲存失敗".into();
                eprintln!("settings save failed: {e}");
            } else {
                println!("settings saved tabs={}", self.state.tabs.len());
            }
        }
    }
    fn accept(&mut self, r: Response) {
        self.busy = false;
        if let Action::Navigate(key, expected) = &r.action {
            // A navigation response has no status/geometry snapshot. Preserve the
            // previous observations and safe placement until the next full poll.
            self.sync_after_nav = true;
            let same_target = self.target.as_ref() == Some(expected)
                && r.target.as_ref() == Some(expected)
                && uia::foreground(expected);
            if !same_target || self.queued.is_some() {
                return;
            }
            let event = match &r.result {
                Ok(s) if s.current.as_ref() == Some(key) => "navigate:confirmed",
                Ok(s) if s.invoked => "navigate:dispatched-awaiting-header",
                Ok(_) => "navigate:not-routed",
                Err(_) => "navigate:read-error",
            };
            if self.persist {
                action_trace(event);
                if let Ok(s) = &r.result {
                    action_trace(&format!("navigate:worker-ms={}", s.elapsed_ms));
                }
            }
            if let Ok(s) = &r.result {
                if s.current.is_some() {
                    self.current = s.current.clone();
                }
                if s.current.as_ref() == Some(key) {
                    self.requested_nav = None;
                    self.failed_nav = None;
                    self.pending_nav = None;
                    if self.persist {
                        action_trace("navigate:header-confirmed");
                    }
                    return;
                }
                if s.invoked {
                    self.pending_nav = Some((key.clone(), Instant::now()));
                    return;
                }
            }
            if self.requested_nav.as_ref().is_some_and(|(k, _)| k == key) {
                self.requested_nav = None;
                self.failed_nav = Some((key.clone(), Instant::now()));
            }
            return;
        }
        if matches!(r.action, Action::Poll) && self.queued.is_some() && r.result.is_err() {
            return; // Keep the last verified snapshot until the queued action runs.
        }
        if self.target != r.target {
            self.tracker = Tracker::default();
            self.current = None;
            self.placement = None;
            self.pending_nav = None;
        }
        self.target = r.target;
        if let Some(t) = &self.target {
            self.compatibility.begin(t.version.clone());
        }
        let eligible = self.target.as_ref().is_some_and(uia::foreground);
        match r.result {
            Ok(s) => {
                self.scan_count += 1;
                self.total_ms += s.elapsed_ms;
                self.observations = s.marked_scans;
                if s.placement.is_some() {
                    self.good_slots += 1;
                }
                self.placement =
                    refresh_placement(self.placement, s.placement, eligible, Instant::now());
                self.current = s.current;
                self.tracker
                    .observe(&self.state.tabs, &s.observations, self.start.elapsed());
                self.compatibility.observe(
                    s.placement.is_some() && !s.rows.is_empty() && s.marked_scans > 0,
                    eligible,
                );
                match r.action {
                    Action::Add(expected)
                        if self.overlay && eligible && self.target.as_ref() == Some(&expected) =>
                    {
                        if let Some(key) = self.current.clone() {
                            let added = self.state.add(key);
                            self.notice = if added {
                                "已加入目前對話"
                            } else {
                                "對話已存在或分頁已滿"
                            }
                            .into();
                            if added {
                                self.save();
                            }
                        } else {
                            self.notice = "無法唯一辨識目前對話".into();
                        }
                    }
                    _ => {}
                }
                if self
                    .requested_nav
                    .as_ref()
                    .is_some_and(|(k, _)| self.current.as_ref() == Some(k))
                {
                    self.requested_nav = None;
                    self.failed_nav = None;
                    if self.persist {
                        action_trace("navigate:header-confirmed");
                    }
                }
                if let Some((key, _)) = &self.pending_nav {
                    if self.current.as_ref() == Some(key) {
                        self.pending_nav = None;
                        self.notice = "對話切換已確認".into();
                        println!("navigation confirmed");
                    }
                }
                println!(
                    "scan={} rows={} status_rows={} current_resolved={} safe_slot={} elapsed_ms={}",
                    self.scan_count,
                    s.rows.len(),
                    s.marked_scans,
                    self.current.is_some(),
                    self.placement.is_some(),
                    s.elapsed_ms
                );
            }
            Err(e) => {
                // A transient read error is not evidence that the last verified gap moved.
                // refresh_window still enforces exact frame, foreground and the 12s deadline.
                self.compatibility.observe(false, eligible);
                self.notice = "等待重新同步".into();
                eprintln!("read failed: {e}");
            }
        }
    }
    fn visuals(&self) -> Vec<(Status, bool)> {
        self.state
            .tabs
            .iter()
            .map(|k| self.tracker.get(k, self.start.elapsed()))
            .collect()
    }
}
unsafe fn fill(h: HDC, r: RECT, c: u32) {
    let b = CreateSolidBrush(c);
    FillRect(h, &r, b);
    DeleteObject(b);
}
unsafe fn text(h: HDC, s: &str, mut r: RECT, c: u32, center: bool) {
    let mut v = wide(s);
    SetTextColor(h, c);
    DrawTextW(
        h,
        v.as_mut_ptr(),
        (v.len() - 1) as i32,
        &mut r,
        DT_SINGLELINE
            | DT_VCENTER
            | DT_END_ELLIPSIS
            | DT_NOPREFIX
            | if center { DT_CENTER } else { DT_LEFT },
    );
}
unsafe fn line(h: HDC, x: i32, y: i32, x2: i32, y2: i32) {
    MoveToEx(h, x, y, null_mut());
    LineTo(h, x2, y2);
}
unsafe fn status_icon(
    h: HDC,
    x: i32,
    y: i32,
    status: Status,
    unread: bool,
    phase: u128,
    dark: bool,
) {
    let c = match status {
        Status::Running => {
            if dark {
                rgb(145, 188, 229)
            } else {
                rgb(71, 133, 177)
            }
        }
        Status::Finished => {
            if dark {
                rgb(145, 191, 162)
            } else {
                rgb(72, 142, 99)
            }
        }
        Status::Unread => {
            if dark {
                rgb(190, 173, 222)
            } else {
                rgb(133, 105, 181)
            }
        }
        Status::Error => rgb(211, 100, 100),
        Status::Attention => rgb(211, 171, 94),
        _ => rgb(145, 154, 167),
    };
    let pen = CreatePen(PS_SOLID, 2, c);
    let old = SelectObject(h, pen);
    let oldb = SelectObject(h, GetStockObject(NULL_BRUSH));
    match status {
        Status::Running => {
            let a = phase as f64 / 150.0;
            let p = |a: f64| {
                (
                    x + (6.0 * a.cos()).round() as i32,
                    y + (6.0 * a.sin()).round() as i32,
                )
            };
            let (sx, sy) = p(a);
            let (ex, ey) = p(a + 4.4);
            Arc(h, x - 7, y - 7, x + 7, y + 7, sx, sy, ex, ey);
        }
        Status::Finished => {
            line(h, x - 5, y, x - 1, y + 4);
            line(h, x - 1, y + 4, x + 6, y - 5);
        }
        Status::Unread => {
            Ellipse(h, x - 6, y - 6, x + 7, y + 7);
        }
        Status::Idle => {
            Ellipse(h, x - 6, y - 6, x + 7, y + 7);
            line(h, x - 3, y, x + 4, y);
        }
        Status::Error => {
            Ellipse(h, x - 6, y - 6, x + 7, y + 7);
            line(h, x - 3, y - 3, x + 4, y + 4);
            line(h, x - 3, y + 3, x + 4, y - 4);
        }
        Status::Attention => {
            line(h, x, y - 6, x - 6, y + 5);
            line(h, x - 6, y + 5, x + 6, y + 5);
            line(h, x + 6, y + 5, x, y - 6);
            line(h, x, y - 2, x, y + 2);
        }
        Status::Unknown => {
            line(h, x - 4, y, x + 5, y);
        }
    }
    SelectObject(h, old);
    DeleteObject(pen);
    if unread && status != Status::Unread {
        let p = CreatePen(
            PS_SOLID,
            1,
            if dark {
                rgb(190, 173, 222)
            } else {
                rgb(133, 105, 181)
            },
        );
        let old = SelectObject(h, p);
        Ellipse(h, x + 6, y - 9, x + 13, y - 2);
        SelectObject(h, old);
        DeleteObject(p);
    }
    SelectObject(h, oldb);
}
unsafe fn draw(h: HWND, m: &Model) {
    let mut ps: PAINTSTRUCT = std::mem::zeroed();
    let dest = BeginPaint(h, &mut ps);
    let mut r: RECT = std::mem::zeroed();
    GetClientRect(h, &mut r);
    let w = r.right;
    let ht = r.bottom;
    let mem = CreateCompatibleDC(dest);
    let bitmap = CreateCompatibleBitmap(dest, w.max(1), ht.max(1));
    let old = SelectObject(mem, bitmap);
    let bg = if m.state.dark {
        rgb(24, 26, 30)
    } else {
        rgb(248, 249, 251)
    };
    let panel = if m.state.dark {
        rgb(45, 51, 58)
    } else {
        rgb(225, 232, 235)
    };
    let fg = if m.state.dark {
        rgb(228, 232, 239)
    } else {
        rgb(36, 42, 48)
    };
    fill(mem, r, bg);
    SetBkMode(mem, TRANSPARENT as i32);
    let font = CreateFontW(
        -14,
        0,
        0,
        0,
        400,
        0,
        0,
        0,
        DEFAULT_CHARSET as u32,
        0,
        0,
        CLEARTYPE_QUALITY as u32,
        0,
        wide("Microsoft JhengHei UI").as_ptr(),
    );
    let prev = SelectObject(mem, font);
    let saved = SaveDC(mem);
    IntersectClipRect(mem, 0, 0, (w - GUTTER).max(0), ht);
    let now = m.start.elapsed();
    for (i, k) in m.state.tabs.iter().enumerate() {
        let x = i as i32 * TAB - m.scroll.position.round() as i32;
        if x + TAB < 0 || x > w - GUTTER {
            continue;
        }
        if m.current.as_ref() == Some(k) {
            fill(
                mem,
                RECT {
                    left: x + 2,
                    top: 3,
                    right: x + TAB - 3,
                    bottom: ht - 3,
                },
                panel,
            );
        }
        let pending = m
            .requested_nav
            .as_ref()
            .is_some_and(|(key, t)| key == k && t.elapsed() < Duration::from_secs(12));
        let failed = m
            .failed_nav
            .as_ref()
            .is_some_and(|(key, t)| key == k && t.elapsed() < Duration::from_secs(3));
        if pending || failed {
            fill(
                mem,
                RECT {
                    left: x + 4,
                    top: ht - 3,
                    right: x + TAB - 4,
                    bottom: ht - 1,
                },
                if failed {
                    rgb(211, 100, 100)
                } else {
                    rgb(124, 181, 223)
                },
            );
        }
        let (s, u) = m.tracker.get(k, now);
        status_icon(mem, x + 15, ht / 2, s, u, now.as_millis(), m.state.dark);
        let title = if m.fixture_labels {
            format!("測試分頁 {:02}", i + 1)
        } else {
            k.title.clone()
        };
        text(
            mem,
            &title,
            RECT {
                left: x + 32,
                top: 0,
                right: x + TAB - 28,
                bottom: ht,
            },
            fg,
            false,
        );
        text(
            mem,
            "×",
            RECT {
                left: x + TAB - 28,
                top: 0,
                right: x + TAB - 4,
                bottom: ht,
            },
            fg,
            true,
        );
    }
    RestoreDC(mem, saved);
    fill(
        mem,
        RECT {
            left: (w - GUTTER).max(0),
            top: 0,
            right: w,
            bottom: ht,
        },
        bg,
    );
    for (i, s) in ["‹", "›", "+", "⋯"].iter().enumerate() {
        let x = w - GUTTER + i as i32 * 27;
        text(
            mem,
            s,
            RECT {
                left: x,
                top: 0,
                right: x + 27,
                bottom: ht,
            },
            fg,
            true,
        );
    }
    SelectObject(mem, prev);
    DeleteObject(font);
    BitBlt(dest, 0, 0, w, ht, mem, 0, 0, SRCCOPY);
    SelectObject(mem, old);
    if m.fixture_labels && m.scan_count > 0 {
        if let Some(path) = m.fixture_capture.as_ref() {
            static DONE: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);
            if !DONE.swap(true, std::sync::atomic::Ordering::Relaxed) {
                if let Err(e) = capture_bitmap(mem, bitmap, w, ht, path) {
                    eprintln!("Fixture capture failed: {e}");
                }
            }
        }
    }
    DeleteObject(bitmap);
    DeleteDC(mem);
    EndPaint(h, &ps);
}
unsafe fn capture_bitmap(
    dc: HDC,
    bitmap: HBITMAP,
    w: i32,
    h: i32,
    path: &std::path::Path,
) -> io::Result<()> {
    if w <= 0 || h <= 0 || w > 4096 || h > 512 {
        return Err(io::Error::other("Invalid fixture dimensions"));
    }
    let mut info: BITMAPINFO = std::mem::zeroed();
    info.bmiHeader.biSize = std::mem::size_of::<BITMAPINFOHEADER>() as u32;
    info.bmiHeader.biWidth = w;
    info.bmiHeader.biHeight = -h;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;
    let len = (w * h * 4) as usize;
    let mut bits = vec![0u8; len];
    if GetDIBits(
        dc,
        bitmap,
        0,
        h as u32,
        bits.as_mut_ptr() as *mut _,
        &mut info,
        DIB_RGB_COLORS,
    ) != h
    {
        return Err(io::Error::last_os_error());
    }
    let mut out = Vec::with_capacity(54 + len);
    out.extend_from_slice(b"BM");
    out.extend_from_slice(&((54 + len) as u32).to_le_bytes());
    out.extend_from_slice(&[0; 4]);
    out.extend_from_slice(&54u32.to_le_bytes());
    out.extend_from_slice(&40u32.to_le_bytes());
    out.extend_from_slice(&w.to_le_bytes());
    out.extend_from_slice(&(-h).to_le_bytes());
    out.extend_from_slice(&1u16.to_le_bytes());
    out.extend_from_slice(&32u16.to_le_bytes());
    out.extend_from_slice(&[0; 4]);
    out.extend_from_slice(&(len as u32).to_le_bytes());
    out.extend_from_slice(&[0; 16]);
    out.extend_from_slice(&bits);
    std::fs::write(path, out)
}
unsafe fn refresh_window(h: HWND, m: &mut Model) {
    // Exact frame + DPI match, foreground, freshness, and verified gap are all required.
    let slot = if m.overlay {
        m.target.as_ref().and_then(|t| {
            if uia::foreground(t) {
                verified_slot(m.placement, uia::frame(t), Instant::now())
            } else {
                None
            }
        })
    } else {
        None
    };
    if m.overlay {
        if let Some(s) = slot {
            let target = m.target.as_ref().unwrap().hwnd as HWND;
            let owner = GetWindow(h, GW_OWNER);
            let topmost = GetWindowLongPtrW(h, GWL_EXSTYLE) as u32 & WS_EX_TOPMOST != 0;
            let repair = !topmost
                && owner != target
                && m.last_z_order_attempt
                    .is_none_or(|t| t.elapsed() >= Duration::from_secs(2));
            if !m.visible || m.last_slot != Some(s) || repair {
                m.last_z_order_attempt = Some(Instant::now());
                // An owned popup is guaranteed to stay above its owner even if a desktop
                // window manager refuses TOPMOST. Never alter the official window.
                if !owner.is_null() && owner != target {
                    SetWindowLongPtrW(h, GWLP_HWNDPARENT, 0);
                }
                let mut positioned = SetWindowPos(
                    h,
                    HWND_TOPMOST,
                    s.left,
                    s.top,
                    s.width(),
                    s.height(),
                    SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER,
                );
                if positioned != 0 && GetWindowLongPtrW(h, GWL_EXSTYLE) as u32 & WS_EX_TOPMOST == 0
                {
                    SetWindowLongPtrW(h, GWLP_HWNDPARENT, target as isize);
                    if GetWindow(h, GW_OWNER) == target {
                        positioned = SetWindowPos(
                            h,
                            HWND_TOP,
                            s.left,
                            s.top,
                            s.width(),
                            s.height(),
                            SWP_NOACTIVATE | SWP_SHOWWINDOW | SWP_NOOWNERZORDER,
                        );
                    }
                }
                if positioned != 0 {
                    if !m.visible && m.persist {
                        action_trace("rail:shown");
                    }
                    m.visible = true;
                    m.last_slot = Some(s);
                    InvalidateRect(h, null(), 0);
                    println!("overlay visible width={} height={}", s.width(), s.height());
                } else {
                    ShowWindow(h, SW_HIDE);
                    m.visible = false;
                    m.last_slot = None;
                    eprintln!("overlay placement failed");
                }
            }
        } else if m.visible {
            ShowWindow(h, SW_HIDE);
            // Detach when hidden so the rail does not follow unrelated windows.
            if !GetWindow(h, GW_OWNER).is_null() {
                SetWindowLongPtrW(h, GWLP_HWNDPARENT, 0);
            }
            m.visible = false;
            if m.persist {
                action_trace("rail:hidden");
            }
            m.last_slot = None;
            m.last_z_order_attempt = None;
            println!("overlay hidden");
        }
    }
}
unsafe extern "system" fn proc(h: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    let Some(state) = MODEL.get() else {
        return DefWindowProcW(h, msg, wp, lp);
    };
    match msg {
        WM_PAINT => {
            if let Ok(m) = state.lock() {
                draw(h, &m);
            }
            0
        }
        WM_ERASEBKGND => 1,
        WM_MOUSEACTIVATE => MA_NOACTIVATE as LRESULT,
        WM_TIMER | WM_WORKER_READY | WM_FOREGROUND_CHANGED => {
            let mut m = state.lock().unwrap();
            if m.timeout.is_some_and(|limit| m.start.elapsed() >= limit) {
                drop(m);
                DestroyWindow(h);
                return 0;
            }
            if msg == WM_TIMER && wp == 2 {
                let mut r: RECT = std::mem::zeroed();
                GetClientRect(h, &mut r);
                let max = max_scroll(&m, r.right);
                let now = Instant::now();
                let dt = m
                    .animation_clock
                    .replace(now)
                    .map_or(0.016, |last| now.duration_since(last).as_secs_f64());
                let moving = m.scroll.frame(dt, max);
                let spinning =
                    m.visible && m.last_visual.iter().any(|(s, _)| *s == Status::Running);
                if !moving && !spinning {
                    KillTimer(h, 2);
                    m.animation_clock = None;
                }
                if m.visible {
                    InvalidateRect(h, null(), 0);
                }
                return 0;
            }
            let mut update = false;
            while let Ok(response) = m.rx.try_recv() {
                m.accept(response);
                update = true;
            }
            if m.pending_nav
                .as_ref()
                .is_some_and(|(_, t)| t.elapsed() > Duration::from_secs(12))
            {
                m.pending_nav = None;
                m.notice = "切換未確認".into();
            }
            if m.requested_nav
                .as_ref()
                .is_some_and(|(_, t)| t.elapsed() >= Duration::from_secs(12))
            {
                if let Some((key, _)) = m.requested_nav.take() {
                    m.failed_nav = Some((key, Instant::now()));
                    if m.persist {
                        action_trace("navigate:timeout");
                    }
                    update = true;
                }
            }
            if m.failed_nav
                .as_ref()
                .is_some_and(|(_, t)| t.elapsed() >= Duration::from_secs(3))
            {
                m.failed_nav = None;
                update = true;
            }
            refresh_window(h, &mut m);
            if !m.busy {
                if let Some(action) = m.queued.take() {
                    m.request(action);
                }
            }
            let visuals = m.visuals();
            let active =
                visuals.iter().any(|(s, _)| *s == Status::Running) || m.pending_nav.is_some();
            let foreground = m.target.as_ref().is_some_and(uia::foreground);
            let dirty = foreground
                && m.target.as_ref().is_some_and(|t| {
                    verified_slot(m.placement, uia::frame(t), Instant::now()).is_none()
                });
            let entered = foreground && !m.was_foreground;
            if !m.busy || !foreground {
                m.was_foreground = foreground;
            }
            let due = poll_due(
                m.last_request.elapsed(),
                foreground,
                !m.state.tabs.is_empty(),
                active,
                m.busy,
            ) || (!m.busy
                && (m.target.is_none() || dirty)
                && m.last_request.elapsed() >= Duration::from_secs(3));
            let priority = !m.busy
                && (entered
                    || (m.pending_nav.is_some()
                        && m.last_request.elapsed() >= Duration::from_millis(500)));
            let scrolling = (m.scroll.position - m.scroll.target).abs() > 0.35;
            let quiet = !foreground || !recent_input();
            // Bounded deferral: never let continuous typing starve status updates.
            if priority
                || nav_sync_due(
                    m.sync_after_nav,
                    m.busy,
                    quiet,
                    scrolling,
                    m.last_request.elapsed(),
                )
                || (due
                    && ((quiet && !scrolling)
                        || m.last_request.elapsed() >= Duration::from_secs(8)))
            {
                m.request(Action::Poll);
            }
            if visuals != m.last_visual {
                m.last_visual = visuals;
                update = true;
            }
            if m.visible
                && m.last_visual.iter().any(|(s, _)| *s == Status::Running)
                && m.animation_clock.is_none()
            {
                m.animation_clock = Some(Instant::now());
                SetTimer(h, 2, 16, None);
            }
            if m.visible && (update || active) {
                InvalidateRect(h, null(), 0);
            }
            0
        }
        WM_MOUSEWHEEL | WM_MOUSEHWHEEL => {
            let mut m = state.lock().unwrap();
            let mut r: RECT = std::mem::zeroed();
            GetClientRect(h, &mut r);
            let max = max_scroll(&m, r.right);
            let d = (wp >> 16) as u16 as i16;
            let delta = d as f64 / 120.0 * 112.0 * if msg == WM_MOUSEWHEEL { -1.0 } else { 1.0 };
            m.scroll.nudge(delta, max);
            if m.animation_clock.is_none() {
                m.scroll.frame(0.016, max);
                m.animation_clock = Some(Instant::now());
                SetTimer(h, 2, 16, None);
                InvalidateRect(h, null(), 0);
            }
            0
        }
        WM_LBUTTONUP => {
            let mut m = state.lock().unwrap();
            if m.persist {
                action_trace("click:received");
            }
            let mut r: RECT = std::mem::zeroed();
            GetClientRect(h, &mut r);
            let x = lp as u16 as i16 as i32;
            let max = max_scroll(&m, r.right);
            if x >= r.right - GUTTER {
                match (x - (r.right - GUTTER)) / 27 {
                    0 => {
                        m.scroll.nudge(-200.0, max);
                        if m.animation_clock.is_none() {
                            m.scroll.frame(0.016, max);
                            m.animation_clock = Some(Instant::now());
                            SetTimer(h, 2, 16, None);
                        }
                    }
                    1 => {
                        m.scroll.nudge(200.0, max);
                        if m.animation_clock.is_none() {
                            m.scroll.frame(0.016, max);
                            m.animation_clock = Some(Instant::now());
                            SetTimer(h, 2, 16, None);
                        }
                    }
                    2 if m.overlay => {
                        if let Some(t) = m.target.clone().filter(uia::foreground) {
                            m.request(Action::Add(t));
                        }
                    }
                    3 => {
                        m.state.dark = !m.state.dark;
                        m.save();
                    }
                    _ => {}
                }
            } else if m.overlay && x >= 0 && m.target.as_ref().is_some_and(uia::foreground) {
                let at = x + m.scroll.position.round() as i32;
                let idx = (at / TAB) as usize;
                if idx < m.state.tabs.len() {
                    if at % TAB > TAB - 28 {
                        m.state.tabs.remove(idx);
                        m.save();
                        let max = max_scroll(&m, r.right);
                        m.scroll.frame(0.1, max);
                    } else {
                        let k = m.state.tabs[idx].clone();
                        let t = m.target.clone().unwrap();
                        m.pending_nav = None;
                        m.requested_nav = Some((k.clone(), Instant::now()));
                        m.failed_nav = None;
                        if m.persist {
                            action_trace("click:navigate");
                        }
                        m.request(Action::Navigate(k, t));
                    }
                }
            }
            InvalidateRect(h, null(), 0);
            0
        }
        WM_DESTROY => {
            WAKE_HWND.store(0, std::sync::atomic::Ordering::Release);
            KillTimer(h, 1);
            KillTimer(h, 2);
            PostQuitMessage(0);
            0
        }
        _ => DefWindowProcW(h, msg, wp, lp),
    }
}
pub fn run(seconds: u32, overlay: bool, fixture_labels: bool) -> io::Result<()> {
    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    }
    let _guard = Instance::acquire(if overlay {
        r"Local\ChatGPTWorkspaceNative.TabRail.Singleton"
    } else {
        r"Local\ChatGPTWorkspaceNative.RustPreview.Singleton"
    })?;
    let state = RailState::load_isolated(&data_dir()?)?;
    let (send, recv) = mpsc::sync_channel(1);
    let (response, rx) = mpsc::channel();
    thread::spawn(move || worker(recv, response));
    let start = Instant::now();
    let mut model = Model {
        state,
        tracker: Tracker::default(),
        current: None,
        target: None,
        placement: None,
        compatibility: Compatibility::default(),
        scroll: Scroll::default(),
        animation_clock: None,
        start,
        timeout: (seconds != 0 || !overlay)
            .then(|| Duration::from_secs(seconds.clamp(5, 300) as u64)),
        persist: overlay && seconds == 0,
        queued: None,
        last_request: start,
        was_foreground: false,
        rx,
        tx: send,
        busy: false,
        overlay,
        fixture_labels,
        fixture_capture: if fixture_labels {
            std::env::var_os("RAIL_RUST_FIXTURE_CAPTURE").map(std::path::PathBuf::from)
        } else {
            None
        },
        visible: !overlay,
        last_visual: vec![],
        last_slot: None,
        last_z_order_attempt: None,
        scan_count: 0,
        good_slots: 0,
        observations: 0,
        total_ms: 0,
        sync_after_nav: false,
        pending_nav: None,
        requested_nav: None,
        failed_nav: None,
        notice: String::new(),
    };
    model.request(Action::Poll);
    MODEL
        .set(Mutex::new(model))
        .map_err(|_| io::Error::other("Model already initialized"))?;
    unsafe {
        let instance = GetModuleHandleW(null());
        let cls = wide("ChatGPTDesktopTabsRustIntegrated");
        let wc = WNDCLASSW {
            lpfnWndProc: Some(proc),
            hInstance: instance,
            lpszClassName: cls.as_ptr(),
            hCursor: LoadCursorW(null_mut(), IDC_ARROW),
            ..std::mem::zeroed()
        };
        if RegisterClassW(&wc) == 0 {
            return Err(io::Error::last_os_error());
        }
        let title = wide(if overlay {
            "Desktop Tabs Rust overlay alpha"
        } else {
            "Desktop Tabs Rust — isolated test"
        });
        let h = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | if overlay { WS_EX_TOPMOST } else { 0 },
            cls.as_ptr(),
            title.as_ptr(),
            WS_POPUP | if overlay { 0 } else { WS_BORDER },
            80,
            80,
            860,
            34,
            null_mut(),
            null_mut(),
            instance,
            null(),
        );
        if h.is_null() {
            return Err(io::Error::last_os_error());
        }
        if !overlay {
            ShowWindow(h, SW_SHOWNOACTIVATE);
        }
        WAKE_HWND.store(h as isize, std::sync::atomic::Ordering::Release);
        SetTimer(h, 1, 150, None);
        // The existing timer is also the fallback if the system hook is unavailable.
        let foreground_hook = if overlay {
            SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND,
                EVENT_SYSTEM_FOREGROUND,
                null_mut(),
                Some(foreground_changed),
                0,
                0,
                WINEVENT_OUTOFCONTEXT,
            )
        } else {
            null_mut()
        };
        let mut msg: MSG = std::mem::zeroed();
        loop {
            let n = GetMessageW(&mut msg, null_mut(), 0, 0);
            if n < 0 {
                return Err(io::Error::last_os_error());
            }
            if n == 0 {
                break;
            }
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        if !foreground_hook.is_null() {
            UnhookWinEvent(foreground_hook);
        }
    }
    let m = MODEL.get().unwrap().lock().unwrap();
    println!("integrated scans={} verified_slots={} status_rows={} mean_ms={} compatibility={} overlay={}",m.scan_count,m.good_slots,m.observations,if m.scan_count>0{m.total_ms/m.scan_count as u128}else{0},m.compatibility.status,overlay);
    if m.scan_count == 0 {
        return Err(io::Error::other("No successful integrated scan"));
    }
    Ok(())
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn background_scan_does_not_erase_or_extend_verified_gap() {
        use chatgpt_desktop_tabs::geometry::Rect;
        let frame = Rect {
            left: 0,
            top: 0,
            right: 1200,
            bottom: 800,
        };
        let slot = Rect {
            left: 120,
            top: 0,
            right: 900,
            bottom: 30,
        };
        let p = Placement {
            frame,
            slot,
            dpi: 96,
        };
        let now = Instant::now();
        let cached = refresh_placement(None, Some(p), true, now);
        let later = now + Duration::from_secs(10);
        let background = refresh_placement(cached, None, false, later);
        assert_eq!(
            verified_slot(background, Some((frame, 96)), later),
            Some(slot)
        );
        assert_eq!(verified_slot(background, Some((frame, 120)), later), None);
        assert_eq!(verified_slot(background, None, later), None);
        assert_eq!(
            verified_slot(background, Some((frame, 96)), now + Duration::from_secs(12)),
            None
        );
        let measured = refresh_placement(background, Some(p), false, later);
        assert_eq!(
            verified_slot(measured, Some((frame, 96)), now + Duration::from_secs(12)),
            Some(slot)
        );
        assert!(refresh_placement(cached, None, true, later).is_none());
    }
    #[test]
    fn post_navigation_sync_waits_for_idle_and_never_overlaps_worker() {
        let ready = Duration::from_millis(350);
        assert!(nav_sync_due(true, false, true, false, ready));
        assert!(!nav_sync_due(true, true, true, false, ready));
        assert!(!nav_sync_due(true, false, false, false, ready));
        assert!(!nav_sync_due(true, false, true, true, ready));
        assert!(!nav_sync_due(
            true,
            false,
            true,
            false,
            Duration::from_millis(349)
        ));
        assert!(!nav_sync_due(false, false, true, false, ready));
    }
    #[test]
    fn cancelled_scan_avoids_uia() {
        let cancel = std::sync::atomic::AtomicBool::new(true);
        let target = Target {
            hwnd: 0,
            pid: 0,
            version: String::new(),
        };
        let err = uia::read_live(&target, &[], true, None, Some(&cancel))
            .err()
            .expect("cancelled before UIA");
        assert_eq!(err.code().0, 0x800704C7u32 as i32);
    }
    #[test]
    fn singleton_excludes_another_thread() {
        let name = format!(r"Local\ChatGPTDesktopTabsRust.Test.{}", std::process::id());
        let lock = Instance::acquire(&name).unwrap();
        let other = name.clone();
        assert!(thread::spawn(move || Instance::acquire(&other).is_err())
            .join()
            .unwrap());
        drop(lock);
        assert!(thread::spawn(move || Instance::acquire(&name).is_ok())
            .join()
            .unwrap());
    }
}
