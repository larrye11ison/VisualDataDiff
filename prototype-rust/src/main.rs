//! VisualDataDiff Rust prototype - evaluation only.
//!
//! Usage: vdd-proto <left.csv> <right.csv> [--key col1,col2] [--ignore-case] [--trim] [--bench-only]

mod diff;
mod grid;
mod load;

use eframe::egui;
use std::collections::VecDeque;
use std::path::PathBuf;
use std::time::Instant;

struct Args {
    left: PathBuf,
    right: PathBuf,
    opts: diff::Options,
    bench_only: bool,
    auto_scroll: bool,
    exit_after: Option<f32>,
}

fn parse_args() -> Result<Args, String> {
    let mut pos = Vec::new();
    let mut keys = Vec::new();
    let (mut ignore_case, mut trim, mut bench_only, mut auto_scroll) = (false, false, false, false);
    let mut exit_after = None;
    let mut it = std::env::args().skip(1);
    while let Some(a) = it.next() {
        match a.as_str() {
            "--key" => keys = it.next().ok_or("--key needs a value")?.split(',').map(str::to_string).collect(),
            "--ignore-case" => ignore_case = true,
            "--trim" => trim = true,
            "--bench-only" => bench_only = true,
            "--auto-scroll" => auto_scroll = true,
            "--exit-after" => exit_after = Some(it.next().ok_or("--exit-after needs seconds")?.parse::<f32>().map_err(|e| e.to_string())?),
            _ => pos.push(PathBuf::from(a)),
        }
    }
    if pos.len() != 2 {
        return Err("usage: vdd-proto <left.csv> <right.csv> [--key a,b] [--ignore-case] [--trim] [--bench-only]".into());
    }
    let right = pos.pop().unwrap();
    let left = pos.pop().unwrap();
    Ok(Args { left, right, opts: diff::Options { keys, ignore_case, trim }, bench_only, auto_scroll, exit_after })
}

struct App {
    left: load::Table,
    right: load::Table,
    diff: diff::Diff,
    grid: grid::GridState,
    summary: String,
    only_diff_rows: bool,
    hide_identical_cols: bool,
    auto_scroll: bool,
    cpu_ms: VecDeque<f32>,
    dt_ms: VecDeque<f32>,
    started: Instant,
    exit_after: Option<f32>,
    // Full history after a 1s warm-up, for the --exit-after report.
    hist_cpu: Vec<f32>,
    hist_dt: Vec<f32>,
}

impl eframe::App for App {
    fn ui(&mut self, ui: &mut egui::Ui, frame: &mut eframe::Frame) {
        if let Some(cpu) = frame.info().cpu_usage {
            push_capped(&mut self.cpu_ms, cpu * 1000.0);
        }
        let dt = ui.input(|i| i.unstable_dt) * 1000.0;
        push_capped(&mut self.dt_ms, dt);
        if self.started.elapsed().as_secs_f32() > 1.0 {
            if let Some(cpu) = frame.info().cpu_usage {
                self.hist_cpu.push(cpu * 1000.0);
            }
            self.hist_dt.push(dt);
        }
        if let Some(secs) = self.exit_after
            && self.started.elapsed().as_secs_f32() > secs
        {
            report("CPU/frame (ms)", &mut self.hist_cpu);
            report("frame interval (ms)", &mut self.hist_dt);
            self.exit_after = None;
            ui.ctx().send_viewport_cmd(egui::ViewportCommand::Close);
        }
        if self.exit_after.is_some() {
            ui.ctx().request_repaint();
        }

        egui::Panel::top("top").show(ui, |ui| {
            ui.horizontal_wrapped(|ui| {
                ui.label(&self.summary);
            });
            ui.horizontal(|ui| {
                let a = ui.checkbox(&mut self.only_diff_rows, "Only rows with differences").changed();
                let b = ui.checkbox(&mut self.hide_identical_cols, "Hide identical columns").changed();
                if a || b {
                    self.grid.apply_filters(&self.diff, self.only_diff_rows, self.hide_identical_cols);
                }
                ui.separator();
                ui.checkbox(&mut self.auto_scroll, "Benchmark: auto-scroll");
                ui.separator();
                let (avg, max) = stats(&self.cpu_ms);
                let (davg, _) = stats(&self.dt_ms);
                ui.monospace(format!(
                    "CPU/frame avg {avg:5.2} ms  max {max:5.2} ms  |  frame interval {davg:5.1} ms (~{:.0} fps)",
                    if davg > 0.0 { 1000.0 / davg } else { 0.0 }
                ));
            });
        });

        egui::Panel::bottom("bottom").show(ui, |ui| {
            let text = match self.grid.sel {
                Some((r, c)) => {
                    let row = &self.diff.rows[self.grid.visible_rows[r] as usize];
                    let slot = &self.diff.slots[self.grid.visible_cols[c]];
                    let get = |t: &load::Table, ri: u32, ci: Option<usize>| match ci {
                        Some(ci) if ri != diff::NONE => t.cell(ri as usize, ci).to_string(),
                        _ => "∅".to_string(),
                    };
                    format!(
                        "Row {}/{}  [{}]   L: {}   R: {}",
                        r + 1,
                        self.grid.visible_rows.len(),
                        slot.name,
                        get(&self.left, row.left, slot.left),
                        get(&self.right, row.right, slot.right)
                    )
                }
                None => format!("{} rows shown. Click a cell or use the arrow keys.", self.grid.visible_rows.len()),
            };
            ui.label(text);
        });

        if self.auto_scroll {
            // Sweep down ~3 rows per frame, and drift horizontally, wrapping at the end.
            let max_y = self.grid.visible_rows.len() as f32 * grid::ROW_H - self.grid.viewport.y;
            self.grid.scroll.y += grid::ROW_H * 3.0;
            if self.grid.scroll.y >= max_y {
                self.grid.scroll.y = 0.0;
            }
            self.grid.scroll.x += 7.0;
            let max_x: f32 = self.grid.visible_cols.iter().map(|&s| self.grid.widths[s]).sum::<f32>() - self.grid.viewport.x;
            if self.grid.scroll.x >= max_x {
                self.grid.scroll.x = 0.0;
            }
            ui.ctx().request_repaint();
        }

        egui::CentralPanel::default().show(ui, |ui| {
            grid::show(ui, &self.diff, &self.left, &self.right, &mut self.grid);
        });
    }
}

fn push_capped(q: &mut VecDeque<f32>, v: f32) {
    q.push_back(v);
    if q.len() > 120 {
        q.pop_front();
    }
}

fn report(label: &str, v: &mut [f32]) {
    if v.is_empty() {
        eprintln!("{label}: no samples");
        return;
    }
    v.sort_by(f32::total_cmp);
    let pct = |p: f32| v[((v.len() - 1) as f32 * p) as usize];
    let avg = v.iter().sum::<f32>() / v.len() as f32;
    eprintln!(
        "{label}: n={} avg={avg:.2} p50={:.2} p95={:.2} p99={:.2} max={:.2}",
        v.len(),
        pct(0.5),
        pct(0.95),
        pct(0.99),
        v[v.len() - 1]
    );
}

fn stats(q: &VecDeque<f32>) -> (f32, f32) {
    if q.is_empty() {
        return (0.0, 0.0);
    }
    (q.iter().sum::<f32>() / q.len() as f32, q.iter().copied().fold(0.0, f32::max))
}

fn main() -> eframe::Result {
    let args = match parse_args() {
        Ok(a) => a,
        Err(e) => {
            eprintln!("{e}");
            std::process::exit(2);
        }
    };

    let t0 = Instant::now();
    let (l, r) = rayon::join(|| load::Table::load(&args.left), || load::Table::load(&args.right));
    let (left, right) = match (l, r) {
        (Ok(l), Ok(r)) => (l, r),
        (Err(e), _) | (_, Err(e)) => {
            eprintln!("load failed: {e}");
            std::process::exit(1);
        }
    };
    let load_ms = t0.elapsed().as_secs_f64() * 1000.0;

    let t1 = Instant::now();
    let diff = diff::compare(&left, &right, &args.opts);
    let diff_ms = t1.elapsed().as_secs_f64() * 1000.0;

    let orphans_l = diff.rows.iter().filter(|r| r.is_left_orphan()).count();
    let orphans_r = diff.rows.iter().filter(|r| r.is_right_orphan()).count();
    let diff_rows = diff.rows.iter().filter(|r| r.has_diff && !r.is_orphan()).count();
    let mem_mb = (left.heap_bytes() + right.heap_bytes()) as f64 / 1e6;
    let summary = format!(
        "L: {} rows x {} cols   R: {} rows x {} cols   →  {} aligned rows, {} columns | {} rows differ, {} differing cells, {} left-only, {} right-only | key: {} | load {:.0} ms, diff {:.0} ms, table data {:.0} MB",
        left.nrows,
        left.ncols,
        right.nrows,
        right.ncols,
        diff.rows.len(),
        diff.slots.len(),
        diff_rows,
        diff.diff_cell_count(),
        orphans_l,
        orphans_r,
        if diff.key_slots.is_empty() {
            "(row position)".to_string()
        } else {
            diff.key_slots.iter().map(|&s| diff.slots[s].name.clone()).collect::<Vec<_>>().join("+")
        },
        load_ms,
        diff_ms,
        mem_mb
    );
    eprintln!("{summary}");
    if args.bench_only {
        return Ok(());
    }

    let grid = grid::GridState::new(&diff);
    let app = App {
        left,
        right,
        diff,
        grid,
        summary,
        only_diff_rows: false,
        hide_identical_cols: false,
        auto_scroll: args.auto_scroll,
        cpu_ms: VecDeque::new(),
        dt_ms: VecDeque::new(),
        started: Instant::now(),
        exit_after: args.exit_after,
        hist_cpu: Vec::new(),
        hist_dt: Vec::new(),
    };

    eframe::run_native(
        "VisualDataDiff – Rust prototype",
        eframe::NativeOptions {
            viewport: egui::ViewportBuilder::default().with_inner_size([1600.0, 900.0]),
            ..Default::default()
        },
        Box::new(|_cc| Ok(Box::new(app))),
    )
}
