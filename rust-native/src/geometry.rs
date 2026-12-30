//! Screen-pixel placement calculated only from verified native controls.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Rect {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}
impl Rect {
    pub fn width(self) -> i32 {
        self.right.saturating_sub(self.left)
    }
    pub fn height(self) -> i32 {
        self.bottom.saturating_sub(self.top)
    }
    pub fn valid(self) -> bool {
        self.width() > 0 && self.height() > 0
    }
    pub fn intersects(self, other: Self) -> bool {
        self.left < other.right
            && other.left < self.right
            && self.top < other.bottom
            && other.top < self.bottom
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    Menu,
    Caption,
    Action,
}
#[derive(Clone, Copy, Debug)]
pub struct Control {
    pub kind: Kind,
    pub rect: Rect,
}
pub fn safe_slot(root: Rect, controls: &[Control], dpi: u32) -> Option<Rect> {
    if !root.valid() || dpi == 0 {
        return None;
    }
    let scale = |v: i32| ((v as i64 * dpi as i64 + 95) / 96) as i32;
    let margin = scale(6);
    let in_top = |r: Rect| {
        r.valid()
            && r.top < root.top + scale(50)
            && r.bottom > root.top
            && r.left >= root.left
            && r.right <= root.right
    };
    let menus: Vec<_> = controls
        .iter()
        .filter(|c| c.kind == Kind::Menu && in_top(c.rect))
        .collect();
    let captions: Vec<_> = controls
        .iter()
        .filter(|c| c.kind == Kind::Caption && in_top(c.rect))
        .collect();
    if captions.len() < 2 || menus.is_empty() {
        return None;
    }
    let l = menus.iter().map(|c| c.rect.right).max()? + margin;
    let r = captions.iter().map(|c| c.rect.left).min()? - margin;
    let bottom = captions
        .iter()
        .map(|c| c.rect.bottom)
        .min()?
        .min(root.top + scale(48))
        - scale(3);
    let top = root.top + scale(2);
    if r - l < scale(160) || bottom - top < scale(20) {
        return None;
    }
    let mut intervals = vec![(l, r)];
    for c in controls {
        if !c.rect.valid() || c.rect.top >= bottom || c.rect.bottom <= top {
            continue;
        }
        let a = c.rect.left.saturating_sub(margin);
        let b = c.rect.right.saturating_add(margin);
        intervals = intervals
            .into_iter()
            .flat_map(|(x, y)| {
                if b <= x || a >= y {
                    vec![(x, y)]
                } else {
                    vec![(x, a.min(y)), (b.max(x), y)]
                }
            })
            .filter(|(x, y)| y - x >= scale(160))
            .collect();
    }
    let (left, right) = intervals.into_iter().max_by_key(|(x, y)| y - x)?;
    let slot = Rect {
        left,
        top,
        right,
        bottom,
    };
    (slot.valid()
        && !controls
            .iter()
            .any(|c| c.rect.valid() && slot.intersects(c.rect)))
    .then_some(slot)
}
#[cfg(test)]
mod tests {
    use super::*;
    fn r(l: i32, t: i32, r: i32, b: i32) -> Rect {
        Rect {
            left: l,
            top: t,
            right: r,
            bottom: b,
        }
    }
    fn c(k: Kind, l: i32, r_: i32) -> Control {
        Control {
            kind: k,
            rect: r(l, 0, r_, 32),
        }
    }
    fn controls() -> Vec<Control> {
        vec![
            c(Kind::Menu, 0, 120),
            c(Kind::Caption, 900, 950),
            c(Kind::Caption, 950, 1000),
        ]
    }
    #[test]
    fn verified_gap() {
        let x = safe_slot(r(0, 0, 1000, 700), &controls(), 96).unwrap();
        assert_eq!(x, r(126, 2, 894, 29));
    }
    #[test]
    fn missing_caption() {
        let mut x = controls();
        x.pop();
        assert!(safe_slot(r(0, 0, 1000, 700), &x, 96).is_none());
    }
    #[test]
    fn partial_overlap() {
        let mut x = controls();
        x.push(c(Kind::Action, 80, 300));
        let s = safe_slot(r(0, 0, 1000, 700), &x, 96).unwrap();
        assert_eq!(s.left, 306);
    }
    #[test]
    fn splits_gap() {
        let mut x = controls();
        x.push(c(Kind::Action, 400, 500));
        let s = safe_slot(r(0, 0, 1000, 700), &x, 96).unwrap();
        assert_eq!(s.left, 506);
        assert!(!s.intersects(x[3].rect));
    }
    #[test]
    fn too_narrow() {
        let mut x = controls();
        x.push(c(Kind::Action, 150, 880));
        assert!(safe_slot(r(0, 0, 1000, 700), &x, 96).is_none());
    }
    #[test]
    fn dpi_margin() {
        let x = safe_slot(r(0, 0, 1000, 700), &controls(), 120).unwrap();
        assert_eq!(x.left, 128);
        assert_eq!(x.top, 3);
    }
}
