//! Isolated mock window: never overlays or interacts with the official app.
use chatgpt_desktop_tabs::Scroll;
use std::{
    io,
    ptr::{null, null_mut},
    sync::{Mutex, OnceLock},
    time::Instant,
};
use windows_sys::Win32::{
    Foundation::*, Graphics::Gdi::*, System::LibraryLoader::GetModuleHandleW,
    UI::WindowsAndMessaging::*,
};
struct Model {
    scroll: Scroll,
    started: Instant,
    timeout: u32,
    dark: bool,
    active: usize,
    tabs: Vec<(&'static str, u8)>,
}
static MODEL: OnceLock<Mutex<Model>> = OnceLock::new();
const TAB: i32 = 154;
const GUTTER: i32 = 104;
fn rgb(r: u32, g: u32, b: u32) -> u32 {
    r | (g << 8) | (b << 16)
}
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(Some(0)).collect()
}
fn max_scroll(m: &Model, w: i32) -> f64 {
    (m.tabs.len() as i32 * TAB - (w - GUTTER)).max(0) as f64
}
unsafe fn rect(hdc: HDC, r: RECT, color: u32) {
    let brush = CreateSolidBrush(color);
    FillRect(hdc, &r, brush);
    DeleteObject(brush);
}
unsafe fn label(hdc: HDC, x: i32, y: i32, s: &str, color: u32) {
    let wide = wide(s);
    SetTextColor(hdc, color);
    TextOutW(hdc, x, y, wide.as_ptr(), (wide.len() - 1) as i32);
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
    let bg = if m.dark {
        rgb(24, 26, 30)
    } else {
        rgb(248, 249, 251)
    };
    let panel = if m.dark {
        rgb(48, 53, 60)
    } else {
        rgb(225, 232, 235)
    };
    let fg = if m.dark {
        rgb(228, 232, 239)
    } else {
        rgb(36, 42, 48)
    };
    rect(mem, r, bg);
    SetBkMode(mem, TRANSPARENT as i32);
    let font = CreateFontW(
        -15,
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
    let prev_font = SelectObject(mem, font);
    let saved = SaveDC(mem);
    IntersectClipRect(mem, 0, 0, w - GUTTER, ht);
    for (i, (name, status)) in m.tabs.iter().enumerate() {
        let x = i as i32 * TAB - m.scroll.position.round() as i32;
        if x + TAB < 0 || x > w - GUTTER {
            continue;
        }
        if i == m.active {
            rect(
                mem,
                RECT {
                    left: x + 2,
                    top: 4,
                    right: x + TAB - 3,
                    bottom: ht - 4,
                },
                panel,
            );
        }
        let color = match status {
            0 => rgb(145, 188, 229),
            1 => rgb(145, 191, 162),
            2 => rgb(190, 173, 222),
            3 => rgb(145, 154, 167),
            _ => rgb(232, 144, 144),
        };
        let symbol = match status {
            0 => ["◜", "◝", "◞", "◟"][(m.started.elapsed().as_millis() / 150 % 4) as usize],
            1 => "✓",
            2 => "○",
            3 => "⊖",
            _ => "⊗",
        };
        label(mem, x + 10, 10, symbol, color);
        label(mem, x + 32, 10, name, fg);
        label(mem, x + TAB - 22, 10, "×", fg);
    }
    RestoreDC(mem, saved);
    rect(
        mem,
        RECT {
            left: w - GUTTER,
            top: 0,
            right: w,
            bottom: ht,
        },
        bg,
    );
    for (i, s) in ["‹", "›", "+", "⋯"].iter().enumerate() {
        label(mem, w - GUTTER + 8 + i as i32 * 25, 10, s, fg);
    }
    SelectObject(mem, prev_font);
    DeleteObject(font);
    BitBlt(dest, 0, 0, w, ht, mem, 0, 0, SRCCOPY);
    SelectObject(mem, old);
    DeleteObject(bitmap);
    DeleteDC(mem);
    EndPaint(h, &ps);
}
unsafe extern "system" fn wndproc(h: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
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
        WM_TIMER => {
            let mut m = state.lock().unwrap();
            if m.started.elapsed().as_secs() >= m.timeout as u64 {
                drop(m);
                DestroyWindow(h);
                return 0;
            }
            let mut r: RECT = std::mem::zeroed();
            GetClientRect(h, &mut r);
            let max = max_scroll(&m, r.right);
            m.scroll.frame(0.016, max);
            InvalidateRect(h, null(), 0);
            0
        }
        WM_MOUSEWHEEL | WM_MOUSEHWHEEL => {
            let mut m = state.lock().unwrap();
            let mut r: RECT = std::mem::zeroed();
            GetClientRect(h, &mut r);
            let max = max_scroll(&m, r.right);
            let d = ((wp >> 16) as u16 as i16) as f64 / 120.0
                * 112.0
                * (if msg == WM_MOUSEWHEEL { -1.0 } else { 1.0 });
            m.scroll.nudge(d, max);
            0
        }
        WM_LBUTTONUP => {
            let mut m = state.lock().unwrap();
            let mut r: RECT = std::mem::zeroed();
            GetClientRect(h, &mut r);
            let x = lp as u16 as i16 as i32;
            let max = max_scroll(&m, r.right);
            if x >= r.right - GUTTER {
                match (x - (r.right - GUTTER)) / 25 {
                    0 => m.scroll.nudge(-200.0, max),
                    1 => m.scroll.nudge(200.0, max),
                    2 => m.tabs.push(("示範對話", 3)),
                    _ => m.dark = !m.dark,
                }
            } else if x >= 0 {
                let absolute = x + m.scroll.position as i32;
                let idx = (absolute / TAB) as usize;
                if idx < m.tabs.len() {
                    if absolute % TAB > TAB - 26 {
                        m.tabs.remove(idx);
                        m.active = m.active.min(m.tabs.len().saturating_sub(1));
                    } else {
                        m.active = idx;
                    }
                }
            }
            InvalidateRect(h, null(), 0);
            0
        }
        WM_DESTROY => {
            KillTimer(h, 1);
            PostQuitMessage(0);
            0
        }
        _ => DefWindowProcW(h, msg, wp, lp),
    }
}
pub fn run(seconds: u32) -> io::Result<()> {
    MODEL
        .set(Mutex::new(Model {
            scroll: Scroll::default(),
            started: Instant::now(),
            timeout: seconds.clamp(1, 120),
            dark: true,
            active: 0,
            tabs: vec![
                ("旅行規劃", 0),
                ("程式碼審查", 1),
                ("專案管理", 2),
                ("工作日誌", 3),
                ("測試案例", 4),
                ("設計討論", 1),
                ("今日待辦", 3),
            ],
        }))
        .map_err(|_| io::Error::other("Preview already initialized"))?;
    unsafe {
        let instance = GetModuleHandleW(null());
        let cls = wide("ChatGPTDesktopTabsRustPreview");
        let wc = WNDCLASSW {
            lpfnWndProc: Some(wndproc),
            hInstance: instance,
            lpszClassName: cls.as_ptr(),
            hCursor: LoadCursorW(null_mut(), IDC_ARROW),
            ..std::mem::zeroed()
        };
        if RegisterClassW(&wc) == 0 {
            return Err(io::Error::last_os_error());
        }
        let title = wide("Desktop Tabs Rust • isolated preview");
        let h = CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
            cls.as_ptr(),
            title.as_ptr(),
            WS_POPUP | WS_BORDER,
            80,
            80,
            860,
            38,
            null_mut(),
            null_mut(),
            instance,
            null(),
        );
        if h.is_null() {
            return Err(io::Error::last_os_error());
        }
        ShowWindow(h, SW_SHOWNOACTIVATE);
        SetTimer(h, 1, 16, None);
        let mut msg: MSG = std::mem::zeroed();
        loop {
            let result = GetMessageW(&mut msg, null_mut(), 0, 0);
            if result < 0 {
                return Err(io::Error::last_os_error());
            }
            if result == 0 {
                break;
            }
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
    Ok(())
}
