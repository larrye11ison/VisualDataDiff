//! Hand-rolled, side-by-side, read-only diff grid.
//!
//! Design points (the things TreeDataGrid gets wrong for this use case):
//! * ONE scroll offset and ONE column-width vector drive both panes, so the panes
//!   cannot drift apart - not by resizing, not by scrolling, not by a frame of lag.
//! * Both panes always have identical viewport sizes, so identical scroll limits.
//! * Nothing is "realized": each frame we paint only the visible cells straight
//!   from the diff result. No per-cell objects, no layout/measure pass.

use crate::diff::{Diff, NONE};
use crate::load::Table;
use eframe::egui::{
    self, Color32, CursorIcon, FontId, Key, Painter, Pos2, Rect, Sense, Stroke, StrokeKind, Ui, Vec2, pos2, vec2,
};
use rayon::prelude::*;

pub const ROW_H: f32 = 22.0;
const HEADER_H: f32 = 24.0;
const SB: f32 = 12.0;
const GAP: f32 = 8.0;
const PAD_X: f32 = 5.0;
const MIN_W: f32 = 40.0;
const MAX_AUTO_W: f32 = 600.0;

// Same palette as Views/MainWindow.axaml.cs
const DIFF_BG: Color32 = Color32::from_rgba_unmultiplied_const(0x7F, 0x3F, 0x00, 0x2B);
const ORPHAN_BG: Color32 = Color32::from_rgba_unmultiplied_const(0x46, 0x82, 0xB4, 0x40);
const HATCH: Color32 = Color32::from_rgb(0x60, 0x60, 0x60);
const GRID: Color32 = Color32::from_rgba_unmultiplied_const(0xFF, 0xFF, 0xFF, 0x33);
const SEL: Color32 = Color32::from_rgb(0x3E, 0x9B, 0xFF);
const DIFF_FG: Color32 = Color32::from_rgb(0xDA, 0xA5, 0x20); // Goldenrod
const ORPHAN_FG: Color32 = Color32::from_rgb(0x1E, 0x90, 0xFF); // DodgerBlue
const FG: Color32 = Color32::WHITE;

#[derive(Clone, Copy, PartialEq)]
enum Side {
    Left,
    Right,
}

pub struct GridState {
    pub widths: Vec<f32>, // per slot, shared by both panes
    pub scroll: Vec2,     // shared by both panes
    pub sel: Option<(usize, usize)>, // (visible row, visible col)
    pub visible_rows: Vec<u32>,
    pub visible_cols: Vec<usize>,
    pub viewport: Vec2,
    widths_ready: bool,
}

impl GridState {
    pub fn new(diff: &Diff) -> Self {
        GridState {
            widths: vec![120.0; diff.slots.len()],
            scroll: Vec2::ZERO,
            sel: None,
            visible_rows: (0..diff.rows.len() as u32).collect(),
            visible_cols: (0..diff.slots.len()).collect(),
            viewport: Vec2::ZERO,
            widths_ready: false,
        }
    }

    pub fn apply_filters(&mut self, diff: &Diff, only_diff_rows: bool, hide_identical_cols: bool) {
        self.visible_rows = (0..diff.rows.len() as u32)
            .filter(|&i| !only_diff_rows || diff.rows[i as usize].has_diff)
            .collect();
        self.visible_cols = (0..diff.slots.len())
            .filter(|&s| !hide_identical_cols || diff.slots[s].has_matched_diff || diff.key_slots.contains(&s))
            .collect();
        self.sel = None;
        self.scroll = Vec2::ZERO;
    }

    /// Measure column widths with the real font, over BOTH sides, so one width fits both.
    /// Only the few longest values per column (by byte length) get laid out, which keeps
    /// this cheap for millions of cells.
    fn autosize(&mut self, ui: &Ui, diff: &Diff, left: &Table, right: &Table, font: &FontId) {
        const TOP_K: usize = 6;
        let candidates: Vec<Vec<String>> = diff
            .slots
            .par_iter()
            .map(|slot| {
                fn consider<'a>(top: &mut Vec<(usize, &'a str)>, v: &'a str) {
                    if top.len() < TOP_K || v.len() > top.last().unwrap().0 {
                        top.push((v.len(), v));
                        top.sort_by(|a, b| b.0.cmp(&a.0));
                        top.truncate(TOP_K);
                    }
                }
                let mut top: Vec<(usize, &str)> = Vec::with_capacity(TOP_K + 1);
                if let Some(c) = slot.left {
                    (0..left.nrows).for_each(|r| consider(&mut top, left.cell(r, c)));
                }
                if let Some(c) = slot.right {
                    (0..right.nrows).for_each(|r| consider(&mut top, right.cell(r, c)));
                }
                top.into_iter().map(|(_, s)| s.to_string()).collect()
            })
            .collect();

        let painter = ui.painter();
        let bold = FontId::new(font.size, egui::FontFamily::Proportional);
        for (s, cands) in candidates.into_iter().enumerate() {
            let mut w = painter.layout_no_wrap(header_label(diff, s), bold.clone(), FG).size().x;
            for c in cands {
                w = w.max(painter.layout_no_wrap(c, font.clone(), FG).size().x);
            }
            self.widths[s] = (w + 2.0 * PAD_X + 2.0).clamp(MIN_W, MAX_AUTO_W).ceil();
        }
        self.widths_ready = true;
    }

    fn col_x(&self) -> Vec<f32> {
        let mut xs = Vec::with_capacity(self.visible_cols.len() + 1);
        let mut x = 0.0;
        xs.push(0.0);
        for &s in &self.visible_cols {
            x += self.widths[s];
            xs.push(x);
        }
        xs
    }

    fn content_size(&self, col_x: &[f32]) -> Vec2 {
        vec2(*col_x.last().unwrap(), self.visible_rows.len() as f32 * ROW_H)
    }

    fn clamp_scroll(&mut self, content: Vec2) {
        let max = (content - self.viewport).max(Vec2::ZERO);
        self.scroll = self.scroll.clamp(Vec2::ZERO, max);
    }

    fn ensure_visible(&mut self, row: usize, col: usize, col_x: &[f32]) {
        let (top, bottom) = (row as f32 * ROW_H, (row + 1) as f32 * ROW_H);
        if top < self.scroll.y {
            self.scroll.y = top;
        } else if bottom > self.scroll.y + self.viewport.y {
            self.scroll.y = bottom - self.viewport.y;
        }
        let (l, r) = (col_x[col], col_x[col + 1]);
        if l < self.scroll.x || r - l > self.viewport.x {
            self.scroll.x = l;
        } else if r > self.scroll.x + self.viewport.x {
            self.scroll.x = r - self.viewport.x;
        }
    }
}

fn header_label(diff: &Diff, slot: usize) -> String {
    let s = &diff.slots[slot];
    if diff.key_slots.contains(&slot) { format!("🔑 {}", s.name) } else { s.name.clone() }
}

struct PaneRects {
    header: Rect,
    body: Rect,
    vbar: Rect,
    hbar: Rect,
}

fn pane_rects(r: Rect) -> PaneRects {
    let header = Rect::from_min_max(r.min, pos2(r.max.x - SB, r.min.y + HEADER_H));
    let body = Rect::from_min_max(pos2(r.min.x, header.max.y), pos2(r.max.x - SB, r.max.y - SB));
    let vbar = Rect::from_min_max(pos2(body.max.x, body.min.y), pos2(r.max.x, body.max.y));
    let hbar = Rect::from_min_max(pos2(body.min.x, body.max.y), pos2(body.max.x, r.max.y));
    PaneRects { header, body, vbar, hbar }
}

/// Lays out, handles input for, and paints both panes from the one shared state.
pub fn show(ui: &mut Ui, diff: &Diff, left: &Table, right: &Table, st: &mut GridState) {
    let font = FontId::proportional(13.0);
    if !st.widths_ready {
        st.autosize(ui, diff, left, right, &font);
    }

    let full = ui.available_rect_before_wrap();
    ui.allocate_rect(full, Sense::hover());
    let pane_w = ((full.width() - GAP) / 2.0).floor();
    let lp = pane_rects(Rect::from_min_size(full.min, vec2(pane_w, full.height())));
    let rp = pane_rects(Rect::from_min_size(pos2(full.min.x + pane_w + GAP, full.min.y), vec2(pane_w, full.height())));
    st.viewport = lp.body.size();

    let mut col_x = st.col_x();
    let content = st.content_size(&col_x);

    // ---------- input (all applied to the ONE shared state) ----------
    if ui.rect_contains_pointer(full) {
        let d = ui.input(|i| i.smooth_scroll_delta());
        st.scroll -= d;
    }

    for (pi, p) in [(0, &lp), (1, &rp)] {
        scrollbar(ui, ui.scope_id().with(("vbar", pi)), p.vbar, true, &mut st.scroll.y, content.y, st.viewport.y);
        scrollbar(ui, ui.scope_id().with(("hbar", pi)), p.hbar, false, &mut st.scroll.x, content.x, st.viewport.x);

        // Column resize handles: dragging on either side resizes the shared width.
        for (c, &slot) in st.visible_cols.iter().enumerate() {
            let hx = p.header.min.x + col_x[c + 1] - st.scroll.x;
            if hx < p.header.min.x || hx > p.header.max.x {
                continue;
            }
            let h = Rect::from_min_max(pos2(hx - 3.0, p.header.min.y), pos2(hx + 3.0, p.header.max.y));
            let resp = ui.interact(h, ui.scope_id().with(("resize", pi, slot)), Sense::drag());
            if resp.hovered() || resp.dragged() {
                ui.set_cursor_icon(CursorIcon::ResizeHorizontal);
            }
            if resp.dragged() {
                st.widths[slot] = (st.widths[slot] + resp.drag_delta().x).max(MIN_W);
            }
        }

        let body = ui.interact(p.body, ui.scope_id().with(("body", pi)), Sense::click());
        if body.clicked()
            && let Some(pos) = body.interact_pointer_pos()
        {
            let y = pos.y - p.body.min.y + st.scroll.y;
            let x = pos.x - p.body.min.x + st.scroll.x;
            let row = (y / ROW_H) as usize;
            let col = col_x.partition_point(|&cx| cx <= x).saturating_sub(1);
            if row < st.visible_rows.len() && col < st.visible_cols.len() {
                st.sel = Some((row, col));
            }
        }
    }
    col_x = st.col_x(); // widths may have changed by a resize drag
    let content = st.content_size(&col_x);

    keyboard(ui, st, &col_x);
    st.clamp_scroll(content);
    st.scroll = st.scroll.round(); // whole pixels => crisp text

    // ---------- paint ----------
    paint_pane(ui, &lp, Side::Left, diff, left, st, &col_x, &font);
    paint_pane(ui, &rp, Side::Right, diff, right, st, &col_x, &font);
}

fn keyboard(ui: &Ui, st: &mut GridState, col_x: &[f32]) {
    let nr = st.visible_rows.len();
    let nc = st.visible_cols.len();
    if nr == 0 || nc == 0 {
        return;
    }
    let page = ((st.viewport.y / ROW_H) as usize).saturating_sub(1).max(1);
    let (mut r, mut c) = st.sel.unwrap_or((0, 0));
    let mut moved = false;
    ui.input(|i| {
        let ctrl = i.modifiers.command;
        let mut press = |k: Key, f: &mut dyn FnMut()| {
            if i.key_pressed(k) {
                f();
                moved = true;
            }
        };
        press(Key::ArrowDown, &mut || r = (r + 1).min(nr - 1));
        press(Key::ArrowUp, &mut || r = r.saturating_sub(1));
        press(Key::ArrowRight, &mut || c = (c + 1).min(nc - 1));
        press(Key::ArrowLeft, &mut || c = c.saturating_sub(1));
        press(Key::PageDown, &mut || r = (r + page).min(nr - 1));
        press(Key::PageUp, &mut || r = r.saturating_sub(page));
        press(Key::Home, &mut || if ctrl { r = 0 } else { c = 0 });
        press(Key::End, &mut || if ctrl { r = nr - 1 } else { c = nc - 1 });
    });
    if moved {
        st.sel = Some((r, c));
        st.ensure_visible(r, c, col_x);
    }
}

fn scrollbar(ui: &Ui, id: egui::Id, track: Rect, vertical: bool, offset: &mut f32, content: f32, viewport: f32) {
    let painter = ui.painter_at(track);
    painter.rect_filled(track, 0.0, Color32::from_gray(30));
    if content <= viewport {
        return;
    }
    let len = if vertical { track.height() } else { track.width() };
    let thumb_len = (len * viewport / content).max(24.0).min(len);
    let max_off = content - viewport;
    let travel = (len - thumb_len).max(1.0);
    let ratio = max_off / travel;
    let pos_of = |off: f32| off / max_off * travel;

    let resp = ui.interact(track, id, Sense::click_and_drag());
    let axis = |p: Pos2| if vertical { p.y - track.min.y } else { p.x - track.min.x };
    if (resp.drag_started() || resp.clicked())
        && let Some(p) = resp.interact_pointer_pos()
    {
        let t0 = pos_of(*offset);
        let a = axis(p);
        if a < t0 || a > t0 + thumb_len {
            *offset = ((a - thumb_len / 2.0) * ratio).clamp(0.0, max_off); // jump to pointer
        }
    }
    if resp.dragged() {
        let d = resp.drag_delta();
        *offset = (*offset + if vertical { d.y } else { d.x } * ratio).clamp(0.0, max_off);
    }

    let t0 = pos_of(*offset);
    let thumb = if vertical {
        Rect::from_min_size(pos2(track.min.x + 2.0, track.min.y + t0), vec2(track.width() - 4.0, thumb_len))
    } else {
        Rect::from_min_size(pos2(track.min.x + t0, track.min.y + 2.0), vec2(thumb_len, track.height() - 4.0))
    };
    let col = if resp.dragged() || resp.hovered() { Color32::from_gray(150) } else { Color32::from_gray(100) };
    painter.rect_filled(thumb, 4.0, col);
}

#[allow(clippy::too_many_arguments)]
fn paint_pane(ui: &Ui, p: &PaneRects, side: Side, diff: &Diff, table: &Table, st: &GridState, col_x: &[f32], font: &FontId) {
    let scroll = st.scroll;
    let first_col = col_x.partition_point(|&x| x <= scroll.x).saturating_sub(1);
    let last_col = col_x.partition_point(|&x| x < scroll.x + p.body.width()).min(st.visible_cols.len());
    let first_row = (scroll.y / ROW_H) as usize;
    let last_row = (((scroll.y + p.body.height()) / ROW_H).ceil() as usize).min(st.visible_rows.len());

    // header
    let hp = ui.painter_at(p.header);
    hp.rect_filled(p.header, 0.0, Color32::from_gray(45));
    for c in first_col..last_col {
        let slot = st.visible_cols[c];
        let x0 = p.header.min.x + col_x[c] - scroll.x;
        let cell = Rect::from_min_max(pos2(x0, p.header.min.y), pos2(x0 + st.widths[slot], p.header.max.y));
        let missing = match side {
            Side::Left => diff.slots[slot].left.is_none(),
            Side::Right => diff.slots[slot].right.is_none(),
        };
        let color = if missing {
            Color32::from_gray(110)
        } else if diff.slots[slot].has_matched_diff {
            DIFF_FG
        } else {
            FG
        };
        let g = hp.layout_no_wrap(header_label(diff, slot), font.clone(), color);
        hp.with_clip_rect(cell.shrink2(vec2(PAD_X, 0.0)).intersect(p.header))
            .galley(pos2(cell.min.x + PAD_X, cell.center().y - g.size().y / 2.0), g, color);
        hp.line_segment([pos2(cell.max.x, cell.min.y), pos2(cell.max.x, cell.max.y)], Stroke::new(1.0, GRID));
    }

    // body
    let bp = ui.painter_at(p.body);
    bp.rect_filled(p.body, 0.0, Color32::from_gray(27));
    for vr in first_row..last_row {
        let ri = st.visible_rows[vr] as usize;
        let row = &diff.rows[ri];
        let (my_row, placeholder, orphan_data) = match side {
            Side::Left => (row.left, row.is_right_orphan(), row.is_left_orphan()),
            Side::Right => (row.right, row.is_left_orphan(), row.is_right_orphan()),
        };
        let y0 = p.body.min.y + vr as f32 * ROW_H - scroll.y;
        for c in first_col..last_col {
            let slot = st.visible_cols[c];
            let x0 = p.body.min.x + col_x[c] - scroll.x;
            let cell = Rect::from_min_size(pos2(x0, y0), vec2(st.widths[slot], ROW_H));
            let col_on_side = match side {
                Side::Left => diff.slots[slot].left,
                Side::Right => diff.slots[slot].right,
            };
            let actual_diff = !row.is_orphan() && diff.is_diff(ri, slot);

            if placeholder || col_on_side.is_none() {
                hatch(&bp, cell);
                continue;
            }
            let (bg, fg) = if orphan_data {
                (Some(ORPHAN_BG), ORPHAN_FG)
            } else if actual_diff {
                (Some(DIFF_BG), DIFF_FG)
            } else {
                (None, FG)
            };
            if let Some(bg) = bg {
                bp.rect_filled(cell, 0.0, bg);
            }
            if my_row != NONE
                && let Some(tc) = col_on_side
            {
                let text = table.cell(my_row as usize, tc);
                if !text.is_empty() {
                    let g = bp.layout_no_wrap(text.to_owned(), font.clone(), fg);
                    bp.with_clip_rect(cell.shrink2(vec2(PAD_X - 1.0, 0.0)).intersect(p.body))
                        .galley(pos2(cell.min.x + PAD_X, cell.center().y - g.size().y / 2.0), g, fg);
                }
            }
        }
    }

    // grid lines: one line per visible column / row instead of a border per cell
    let grid = Stroke::new(1.0, GRID);
    for c in first_col..last_col {
        let x = p.body.min.x + col_x[c + 1] - scroll.x - 0.5;
        bp.line_segment([pos2(x, p.body.min.y), pos2(x, p.body.max.y)], grid);
    }
    let right_edge = (p.body.min.x + col_x[last_col] - scroll.x).min(p.body.max.x);
    for vr in first_row..last_row {
        let y = p.body.min.y + (vr + 1) as f32 * ROW_H - scroll.y - 0.5;
        bp.line_segment([pos2(p.body.min.x, y), pos2(right_edge, y)], grid);
    }

    if let Some((r, c)) = st.sel {
        let slot = st.visible_cols[c];
        let x0 = p.body.min.x + col_x[c] - scroll.x;
        let y0 = p.body.min.y + r as f32 * ROW_H - scroll.y;
        let cell = Rect::from_min_size(pos2(x0, y0), vec2(st.widths[slot], ROW_H));
        bp.rect_stroke(cell, 0.0, Stroke::new(2.0, SEL), StrokeKind::Inside);
    }
}

fn hatch(p: &Painter, cell: Rect) {
    let cp = p.with_clip_rect(cell.intersect(p.clip_rect()));
    let stroke = Stroke::new(1.0, HATCH);
    let h = cell.height();
    // Anchor the pattern to absolute x so it is continuous across cells.
    let mut x = (cell.min.x / 10.0).floor() * 10.0 - h;
    while x < cell.max.x {
        cp.line_segment([pos2(x, cell.max.y), pos2(x + h, cell.min.y)], stroke);
        x += 10.0;
    }
}
