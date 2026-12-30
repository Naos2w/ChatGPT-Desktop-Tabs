pub mod geometry;
use serde::{Deserialize, Serialize};
use std::{
    collections::{HashMap, HashSet},
    fs, io,
    path::{Path, PathBuf},
    time::Duration,
};

#[derive(Clone, Debug, Eq, Hash, PartialEq, Deserialize, Serialize)]
#[serde(rename_all = "PascalCase")]
pub struct ChatKey {
    pub title: String,
    pub section: String,
}

#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(rename_all = "PascalCase")]
pub struct RailState {
    pub tabs: Vec<ChatKey>,
    pub dark: bool,
}
impl Default for RailState {
    fn default() -> Self {
        Self {
            tabs: vec![],
            dark: true,
        }
    }
}
impl RailState {
    pub fn parse(input: &str) -> io::Result<Self> {
        let mut state: Self =
            serde_json::from_str(input.trim_start_matches('\u{feff}')).map_err(io::Error::other)?;
        let mut seen = HashSet::new();
        state
            .tabs
            .retain(|k| !k.title.trim().is_empty() && seen.insert(k.clone()));
        state.tabs.truncate(50);
        Ok(state)
    }
    pub fn add(&mut self, key: ChatKey) -> bool {
        if self.tabs.len() >= 50 || key.title.trim().is_empty() || self.tabs.contains(&key) {
            return false;
        }
        self.tabs.push(key);
        true
    }
    pub fn load_isolated(dir: &Path) -> io::Result<Self> {
        for name in ["rail-rust.json", "rail.json"] {
            match fs::read_to_string(dir.join(name)) {
                Ok(s) => return Self::parse(&s),
                Err(e) if e.kind() == io::ErrorKind::NotFound => (),
                Err(e) => return Err(e),
            }
        }
        Ok(Self::default())
    }
    #[cfg(windows)]
    pub fn save_isolated(&self, dir: &Path) -> io::Result<()> {
        use std::os::windows::ffi::OsStrExt;
        use windows_sys::Win32::Storage::FileSystem::{
            MoveFileExW, MOVEFILE_REPLACE_EXISTING, MOVEFILE_WRITE_THROUGH,
        };
        fs::create_dir_all(dir)?;
        let file = dir.join("rail-rust.json");
        let temp = dir.join("rail-rust.json.tmp");
        fs::write(
            &temp,
            serde_json::to_vec_pretty(self).map_err(io::Error::other)?,
        )?;
        let wide = |p: &Path| {
            p.as_os_str()
                .encode_wide()
                .chain(Some(0))
                .collect::<Vec<u16>>()
        };
        if unsafe {
            MoveFileExW(
                wide(&temp).as_ptr(),
                wide(&file).as_ptr(),
                MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH,
            )
        } == 0
        {
            return Err(io::Error::last_os_error());
        }
        Ok(())
    }
}
pub fn data_dir() -> io::Result<PathBuf> {
    std::env::var_os("LOCALAPPDATA")
        .map(|p| PathBuf::from(p).join("ChatGPTWorkspaceNative"))
        .ok_or_else(|| io::Error::new(io::ErrorKind::NotFound, "LOCALAPPDATA not set"))
}
#[derive(Clone, Debug)]
pub struct Row {
    pub key: ChatKey,
    pub selected: bool,
    pub visible: bool,
}
pub fn current_key(rows: &[Row], title: Option<&str>, allow_fallback: bool) -> Option<ChatKey> {
    let marked: Vec<_> = rows.iter().filter(|r| r.selected && r.visible).collect();
    let candidate = if let Some(title) = title {
        let mut matches = rows.iter().filter(|r| r.key.title == title);
        let first = matches.next()?;
        if matches.next().is_some()
            || marked.len() > 1
            || marked.first().is_some_and(|m| m.key != first.key)
        {
            return None;
        }
        first
    } else {
        if !allow_fallback || marked.len() != 1 {
            return None;
        }
        marked[0]
    };
    (rows
        .iter()
        .filter(|r| r.key.title == candidate.key.title)
        .count()
        == 1)
        .then(|| candidate.key.clone())
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub enum Evidence {
    NoMarker,
    Running,
    Unread,
    Ready,
    Completed,
    Attention,
    Error,
}
#[derive(Clone, Copy, Debug, Default, Eq, PartialEq)]
pub enum Status {
    #[default]
    Unknown,
    Idle,
    Running,
    Unread,
    Finished,
    Attention,
    Error,
}
#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct Observation {
    pub evidence: Evidence,
    pub unread: bool,
}
#[derive(Clone, Debug)]
struct Entry {
    status: Status,
    seen: Duration,
    running: bool,
    unread: bool,
    unread_during_run: bool,
    pending: Evidence,
    since: Duration,
    samples: u32,
}
#[derive(Default)]
pub struct Tracker {
    entries: HashMap<ChatKey, Entry>,
}
impl Tracker {
    pub fn observe(
        &mut self,
        keys: &[ChatKey],
        obs: &HashMap<ChatKey, Observation>,
        now: Duration,
    ) {
        self.entries.retain(|k, _| keys.contains(k));
        for key in keys {
            let Some(o) = obs.get(key) else { continue };
            let e = self.entries.entry(key.clone()).or_insert(Entry {
                status: Status::Unknown,
                seen: now,
                running: false,
                unread: false,
                unread_during_run: false,
                pending: o.evidence,
                since: now,
                samples: 0,
            });
            if now.saturating_sub(e.seen) > Duration::from_secs(20) {
                e.running = false;
                e.samples = 0;
                e.status = Status::Unknown;
            }
            e.seen = now;
            e.unread = o.unread || o.evidence == Evidence::Unread;
            match o.evidence {
                Evidence::Running => {
                    e.status = Status::Running;
                    e.running = true;
                    e.unread_during_run = o.unread;
                    e.samples = 0;
                    continue;
                }
                Evidence::Completed | Evidence::Attention | Evidence::Error => {
                    e.status = match o.evidence {
                        Evidence::Completed => Status::Finished,
                        Evidence::Attention => Status::Attention,
                        _ => Status::Error,
                    };
                    e.running = false;
                    e.samples = 0;
                    continue;
                }
                _ => {}
            }
            if e.pending != o.evidence || e.samples == 0 {
                e.pending = o.evidence;
                e.since = now;
                e.samples = 1;
            } else {
                e.samples = e.samples.saturating_add(1);
            }
            let stable =
                e.samples >= 2 && now.saturating_sub(e.since) >= Duration::from_millis(1200);
            if e.running {
                let ended = o.evidence == Evidence::Ready
                    || (o.evidence == Evidence::Unread && !e.unread_during_run);
                if stable && ended {
                    e.status = Status::Finished;
                    e.running = false;
                } else if stable {
                    e.status = Status::Unknown;
                }
            } else if e.status != Status::Finished {
                e.status = if o.evidence == Evidence::Unread {
                    Status::Unread
                } else if matches!(e.status, Status::Attention | Status::Error) && !stable {
                    e.status
                } else {
                    Status::Idle
                };
            }
        }
    }
    pub fn get(&self, key: &ChatKey, now: Duration) -> (Status, bool) {
        self.entries
            .get(key)
            .filter(|e| now.saturating_sub(e.seen) <= Duration::from_secs(20))
            .map(|e| (e.status, e.unread))
            .unwrap_or_default()
    }
}
pub fn poll_due(
    elapsed: Duration,
    foreground: bool,
    has_tabs: bool,
    active: bool,
    busy: bool,
) -> bool {
    !busy
        && (foreground || has_tabs)
        && elapsed
            >= Duration::from_secs(if active {
                3
            } else if foreground {
                5
            } else {
                10
            })
}
#[derive(Default, Debug)]
pub struct Scroll {
    pub position: f64,
    pub target: f64,
    direction: f64,
}
impl Scroll {
    pub fn nudge(&mut self, delta: f64, max: f64) {
        let d = delta.signum();
        if self.direction != 0.0 && self.direction != d {
            self.target = self.position;
        }
        self.direction = d;
        self.target = (self.target + delta).clamp(0.0, max.max(0.0));
    }
    pub fn frame(&mut self, seconds: f64, max: f64) -> bool {
        let max = max.max(0.0);
        self.target = self.target.clamp(0.0, max);
        self.position = self.position.clamp(0.0, max);
        self.position +=
            (self.target - self.position) * (1.0 - (-seconds.clamp(0.0, 0.1) / 0.048).exp());
        if (self.target - self.position).abs() <= 0.35 {
            self.position = self.target;
            self.direction = 0.0;
            false
        } else {
            true
        }
    }
}
#[derive(Default)]
pub struct Compatibility {
    pub version: Option<String>,
    pub previous: Option<String>,
    pub status: &'static str,
    failures: u8,
}
impl Compatibility {
    pub fn begin(&mut self, version: String) {
        if self.version.as_ref() == Some(&version) {
            return;
        }
        self.previous = self.version.replace(version);
        self.status = "Pending";
        self.failures = 0;
    }
    pub fn observe(&mut self, healthy: bool, eligible: bool) -> bool {
        if self.version.is_none() {
            return false;
        }
        if healthy {
            self.status = "Healthy";
            self.failures = 0;
            return false;
        }
        if !eligible {
            self.failures = 0;
            return false;
        }
        self.failures = self.failures.saturating_add(1);
        if self.failures >= 3 && self.status != "NeedsAttention" {
            self.status = "NeedsAttention";
            return true;
        }
        false
    }
}
pub fn package_version(path: &str) -> Option<String> {
    path.split(['\\', '/']).find_map(|part| {
        let prefix = part.split('_').next()?;
        if !prefix.eq_ignore_ascii_case("OpenAI.Codex")
            && !prefix.eq_ignore_ascii_case("OpenAI.ChatGPT")
        {
            return None;
        }
        let v = part.split('_').nth(1)?;
        (v.split('.').count() == 4
            && v.split('.')
                .all(|p| !p.is_empty() && p.parse::<u32>().is_ok()))
        .then(|| v.into())
    })
}
#[cfg(test)]
mod tests {
    use super::*;
    fn key(t: &str, s: &str) -> ChatKey {
        ChatKey {
            title: t.into(),
            section: s.into(),
        }
    }
    fn row(t: &str, s: &str, selected: bool) -> Row {
        Row {
            key: key(t, s),
            selected,
            visible: true,
        }
    }
    fn t(s: u64) -> Duration {
        Duration::from_secs(s)
    }
    #[test]
    fn migration() {
        let mut s=RailState::parse(r#"{"Tabs":[{"Title":"A","Section":"Recent"},{"Title":"A","Section":"Recent"},{"Title":" ","Section":""}],"Dark":false}"#).unwrap();
        assert_eq!(s.tabs.len(), 1);
        assert!(!s.dark);
        assert!(!s.add(key("A", "Recent")));
        assert!(s.add(key("A", "Project")));
        assert!(RailState::parse("{}").is_err());
    }
    #[test]
    fn title_unique() {
        let rows = [row("A", "Recent", false), row("B", "Recent", false)];
        assert_eq!(
            current_key(&rows, Some("A"), false),
            Some(key("A", "Recent"))
        );
    }
    #[test]
    fn ambiguous() {
        let rows = [row("A", "Recent", true), row("A", "Project", false)];
        assert_eq!(current_key(&rows, Some("A"), true), None);
        assert_eq!(current_key(&rows, None, true), None);
    }
    #[test]
    fn marked_fallback() {
        let rows = [row("A", "Recent", true), row("B", "Recent", false)];
        assert_eq!(current_key(&rows, None, true), Some(key("A", "Recent")));
        assert_eq!(current_key(&rows, None, false), None);
        assert_eq!(current_key(&rows, Some("B"), true), None);
    }
    #[test]
    fn status_completion() {
        let k = key("A", "Recent");
        let mut tracker = Tracker::default();
        let mut put = |seconds, evidence, unread| {
            tracker.observe(
                &[k.clone()],
                &HashMap::from([(k.clone(), Observation { evidence, unread })]),
                t(seconds),
            );
            tracker.get(&k, t(seconds))
        };
        assert_eq!(put(0, Evidence::Running, false).0, Status::Running);
        assert_eq!(put(3, Evidence::Unread, true).0, Status::Running);
        assert_eq!(put(6, Evidence::Unread, true), (Status::Finished, true));
        assert_eq!(put(9, Evidence::NoMarker, false), (Status::Finished, false));
    }
    #[test]
    fn no_marker_not_success() {
        let k = key("A", "Recent");
        let mut tr = Tracker::default();
        for (s, e) in [
            (0, Evidence::Running),
            (3, Evidence::NoMarker),
            (6, Evidence::NoMarker),
        ] {
            tr.observe(
                &[k.clone()],
                &HashMap::from([(
                    k.clone(),
                    Observation {
                        evidence: e,
                        unread: false,
                    },
                )]),
                t(s),
            );
        }
        assert_eq!(tr.get(&k, t(6)).0, Status::Unknown);
        assert_eq!(tr.get(&k, t(30)).0, Status::Unknown);
    }
    #[test]
    fn explicit_states() {
        let k = key("A", "");
        let mut tr = Tracker::default();
        for (e, s) in [
            (Evidence::Attention, Status::Attention),
            (Evidence::Error, Status::Error),
            (Evidence::Completed, Status::Finished),
        ] {
            tr.observe(
                &[k.clone()],
                &HashMap::from([(
                    k.clone(),
                    Observation {
                        evidence: e,
                        unread: false,
                    },
                )]),
                t(0),
            );
            assert_eq!(tr.get(&k, t(0)).0, s);
        }
    }
    #[test]
    fn polling() {
        assert!(!poll_due(t(2), true, true, true, false));
        assert!(poll_due(t(3), true, true, true, false));
        assert!(!poll_due(t(5), false, true, false, false));
        assert!(poll_due(t(10), false, true, false, false));
        assert!(!poll_due(t(30), false, false, false, false));
        assert!(!poll_due(t(30), true, true, true, true));
    }
    #[test]
    fn scrolling() {
        let mut s = Scroll::default();
        s.nudge(112.0, 500.0);
        s.frame(0.016, 500.0);
        assert!(s.position > 0.0 && s.position < 112.0);
        s.nudge(-112.0, 500.0);
        assert_eq!(s.target, 0.0);
        for _ in 0..60 {
            s.frame(0.016, 500.0);
        }
        assert_eq!(s.position, 0.0);
        s.nudge(999.0, 200.0);
        assert_eq!(s.target, 200.0);
    }
    #[test]
    fn scrolling_uses_elapsed_time() {
        let mut a = Scroll::default();
        let mut b = Scroll::default();
        a.nudge(200.0, 500.0);
        b.nudge(200.0, 500.0);
        for _ in 0..6 {
            a.frame(0.016, 500.0);
        }
        for _ in 0..3 {
            b.frame(0.032, 500.0);
        }
        assert!((a.position - b.position).abs() < 0.001);
    }
    #[test]
    fn compatibility() {
        let mut m = Compatibility::default();
        m.begin("1.2.3.4".into());
        for _ in 0..4 {
            assert!(!m.observe(false, false));
        }
        assert!(!m.observe(false, true));
        assert!(!m.observe(false, true));
        assert!(m.observe(false, true));
        assert!(!m.observe(false, true));
        m.observe(true, true);
        assert_eq!(m.status, "Healthy");
        m.begin("2.0.0.0".into());
        assert_eq!(m.status, "Pending");
        assert_eq!(m.previous.as_deref(), Some("1.2.3.4"));
    }
    #[test]
    fn version() {
        assert_eq!(
            package_version(
                r"C:\Program Files\WindowsApps\OpenAI.Codex_26.1218.6710.0_x64__abc\app\ChatGPT.exe"
            )
            .as_deref(),
            Some("26.1218.6710.0")
        );
        assert_eq!(package_version("C:/unrelated/ChatGPT.exe"), None);
    }
}
