//! Port of the core of `Services/DataDiffEngine.cs`: header-name column matching,
//! key-based row matching with FIFO handling of duplicate keys, orphan detection.

use crate::load::Table;
use rayon::prelude::*;
use std::collections::{HashMap, VecDeque};

pub const NONE: u32 = u32::MAX;

pub struct Slot {
    pub name: String,
    pub left: Option<usize>,
    pub right: Option<usize>,
    /// Differences among rows that exist on both sides (drives "hide identical columns").
    pub has_matched_diff: bool,
}

pub struct Row {
    pub left: u32,
    pub right: u32,
    pub has_diff: bool,
}

impl Row {
    pub fn is_left_orphan(&self) -> bool {
        self.right == NONE
    }
    pub fn is_right_orphan(&self) -> bool {
        self.left == NONE
    }
    pub fn is_orphan(&self) -> bool {
        self.left == NONE || self.right == NONE
    }
}

pub struct Options {
    pub keys: Vec<String>,
    pub ignore_case: bool,
    pub trim: bool,
}

pub struct Diff {
    pub slots: Vec<Slot>,
    pub rows: Vec<Row>,
    /// rows.len() * slots.len() flags, row-major.
    cell_diff: Vec<u8>,
    pub key_slots: Vec<usize>,
}

impl Diff {
    #[inline]
    pub fn is_diff(&self, row: usize, slot: usize) -> bool {
        self.cell_diff[row * self.slots.len() + slot] != 0
    }

    pub fn diff_cell_count(&self) -> usize {
        self.rows
            .iter()
            .enumerate()
            .filter(|(_, r)| !r.is_orphan())
            .map(|(i, _)| (0..self.slots.len()).filter(|&s| self.is_diff(i, s)).count())
            .sum()
    }
}

fn match_columns(l: &Table, r: &Table) -> Vec<Slot> {
    let mut used = vec![false; r.ncols];
    let mut slots = Vec::new();
    for (li, lname) in l.headers.iter().enumerate() {
        let lname_lc = lname.trim().to_lowercase();
        let ri = (0..r.ncols).find(|&j| !used[j] && r.headers[j].trim().to_lowercase() == lname_lc);
        if let Some(j) = ri {
            used[j] = true;
        }
        slots.push(Slot { name: lname.clone(), left: Some(li), right: ri, has_matched_diff: false });
    }
    for j in 0..r.ncols {
        if !used[j] {
            slots.push(Slot { name: r.headers[j].clone(), left: None, right: Some(j), has_matched_diff: false });
        }
    }
    slots
}

fn norm<'a>(v: &'a str, o: &Options) -> &'a str {
    if o.trim { v.trim() } else { v }
}

fn values_differ(a: &str, b: &str, o: &Options) -> bool {
    let (a, b) = (norm(a, o), norm(b, o));
    if a == b {
        return false;
    }
    if o.ignore_case {
        return a.to_lowercase() != b.to_lowercase();
    }
    true
}

fn build_key(t: &Table, row: usize, cols: &[usize], o: &Options) -> String {
    let mut k = String::new();
    for (i, &c) in cols.iter().enumerate() {
        if i > 0 {
            k.push('\u{1f}');
        }
        k.push_str(norm(t.cell(row, c), o));
    }
    k
}

pub fn compare(l: &Table, r: &Table, o: &Options) -> Diff {
    let mut slots = match_columns(l, r);

    let key_slots: Vec<usize> = o
        .keys
        .iter()
        .filter_map(|k| {
            let k = k.trim().to_lowercase();
            slots.iter().position(|s| s.left.is_some() && s.right.is_some() && s.name.trim().to_lowercase() == k)
        })
        .collect();

    // --- row pairing ---
    let mut rows: Vec<Row> = Vec::with_capacity(l.nrows.max(r.nrows));
    if key_slots.is_empty() {
        for i in 0..l.nrows.max(r.nrows) {
            rows.push(Row {
                left: if i < l.nrows { i as u32 } else { NONE },
                right: if i < r.nrows { i as u32 } else { NONE },
                has_diff: false,
            });
        }
    } else {
        let lcols: Vec<usize> = key_slots.iter().map(|&s| slots[s].left.unwrap()).collect();
        let rcols: Vec<usize> = key_slots.iter().map(|&s| slots[s].right.unwrap()).collect();

        let build_map = |t: &Table, cols: &[usize]| {
            let mut m: HashMap<String, VecDeque<u32>> = HashMap::with_capacity(t.nrows);
            for i in 0..t.nrows {
                m.entry(build_key(t, i, cols, o)).or_default().push_back(i as u32);
            }
            m
        };
        let (mut lmap, mut rmap) = rayon::join(|| build_map(l, &lcols), || build_map(r, &rcols));

        let mut keys: Vec<String> = lmap.keys().chain(rmap.keys()).cloned().collect();
        keys.par_sort_unstable();
        keys.dedup();

        for key in &keys {
            let mut li = lmap.remove(key).unwrap_or_default();
            let mut ri = rmap.remove(key).unwrap_or_default();
            while let (Some(a), Some(b)) = (li.front(), ri.front()) {
                rows.push(Row { left: *a, right: *b, has_diff: false });
                li.pop_front();
                ri.pop_front();
            }
            rows.extend(li.into_iter().map(|a| Row { left: a, right: NONE, has_diff: false }));
            rows.extend(ri.into_iter().map(|b| Row { left: NONE, right: b, has_diff: false }));
        }
    }

    // --- cell comparison (parallel) ---
    let ns = slots.len();
    let mut cell_diff = vec![0u8; rows.len() * ns];
    rows.par_iter_mut().zip(cell_diff.par_chunks_mut(ns.max(1))).for_each(|(row, flags)| {
        let mut any = row.is_orphan();
        for (s, slot) in slots.iter().enumerate() {
            // Like the C# app: a column that exists on only one side is auto-Ignored.
            if slot.left.is_none() || slot.right.is_none() {
                continue;
            }
            let lv = match slot.left {
                Some(c) if row.left != NONE => l.cell(row.left as usize, c),
                _ => "",
            };
            let rv = match slot.right {
                Some(c) if row.right != NONE => r.cell(row.right as usize, c),
                _ => "",
            };
            if values_differ(lv, rv, o) {
                flags[s] = 1;
                any = true;
            }
        }
        row.has_diff = any;
    });

    for (i, row) in rows.iter().enumerate() {
        if row.is_orphan() {
            continue;
        }
        for (s, slot) in slots.iter_mut().enumerate() {
            if cell_diff[i * ns + s] != 0 {
                slot.has_matched_diff = true;
            }
        }
    }

    Diff { slots, rows, cell_diff, key_slots }
}
