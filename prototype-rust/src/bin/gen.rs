//! Generates a left/right CSV pair for benchmarking VisualDataDiff.
//!
//! Usage: gen --rows 200000 --cols 40 --out <dir> [--seed 42]
//!
//! Right side vs left: ~20% of rows have 1-3 changed cells, ~1% of left rows are
//! missing on the right, ~1% extra rows on the right, rows are shuffled, one column
//! exists only on each side, one header differs only by case, and some text columns
//! are deliberately longer on the right so the two sides' natural widths differ.

use std::path::PathBuf;

struct Rng(u64);
impl Rng {
    fn next(&mut self) -> u64 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        self.0
    }
    fn below(&mut self, n: u64) -> u64 {
        self.next() % n
    }
    fn chance(&mut self, pct: u64) -> bool {
        self.below(10_000) < pct * 100
    }
    fn pick<'a>(&mut self, xs: &[&'a str]) -> &'a str {
        xs[self.below(xs.len() as u64) as usize]
    }
}

const WORDS: &[&str] = &[
    "alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf", "hotel", "india", "juliet", "kilo", "lima",
    "mike", "november", "oscar", "papa", "quebec", "romeo", "sierra", "tango", "uniform", "victor", "whiskey",
    "xray", "yankee", "zulu", "Wilhelmina", "MMMMWWW", "lll", "Ω≈ç√", "naïve", "café",
];
const CITIES: &[&str] = &["Springfield", "Rivertown", "Lakeside", "Hillcrest", "Fairview", "Kingston", "Oakridge", "Brookfield"];

fn cell(rng: &mut Rng, col: usize, row: usize) -> String {
    match col % 6 {
        0 => format!("{} {}", rng.pick(WORDS), rng.pick(WORDS)),
        1 => rng.pick(CITIES).to_string(),
        2 => format!("{:.2}", (rng.below(10_000_000) as f64) / 100.0),
        3 => format!("20{:02}-{:02}-{:02}", rng.below(26), 1 + rng.below(12), 1 + rng.below(28)),
        4 => format!("C{:06}-{}", row * 7 % 999_983, rng.below(100)),
        _ => {
            // variable-length free text, occasionally long
            let n = if rng.chance(2) { 20 + rng.below(30) } else { 1 + rng.below(6) };
            (0..n).map(|_| rng.pick(WORDS)).collect::<Vec<_>>().join(" ")
        }
    }
}

fn main() {
    let (mut rows, mut cols, mut out, mut seed) = (50_000usize, 30usize, PathBuf::from("."), 42u64);
    let mut it = std::env::args().skip(1);
    while let Some(a) = it.next() {
        let v = it.next().expect("missing value");
        match a.as_str() {
            "--rows" => rows = v.parse().unwrap(),
            "--cols" => cols = v.parse().unwrap(),
            "--out" => out = PathBuf::from(v),
            "--seed" => seed = v.parse().unwrap(),
            _ => panic!("unknown arg {a}"),
        }
    }
    let mut rng = Rng(seed.max(1));
    std::fs::create_dir_all(&out).unwrap();

    // Columns: id, c1..c{cols-1}. Left also has "left_only", right has "right_only".
    // Header of c2 is upper-cased on the right (case-insensitive match).
    let data_cols = cols - 1;
    let mut lh = vec!["id".to_string()];
    let mut rh = vec!["id".to_string()];
    for c in 1..=data_cols {
        lh.push(format!("col_{c}"));
        rh.push(if c == 2 { format!("COL_{c}") } else { format!("col_{c}") });
    }
    lh.push("left_only".into());
    rh.push("right_only".into());

    let mut left: Vec<Vec<String>> = Vec::with_capacity(rows);
    for r in 0..rows {
        let mut v = vec![format!("ID{:08}", r)];
        v.extend((1..=data_cols).map(|c| cell(&mut rng, c, r)));
        v.push(format!("L{}", rng.below(1000)));
        left.push(v);
    }

    let mut right: Vec<Vec<String>> = Vec::with_capacity(rows + rows / 100);
    for (r, lrow) in left.iter().enumerate() {
        if rng.chance(1) {
            continue; // left orphan
        }
        let mut v: Vec<String> = lrow[..=data_cols].to_vec();
        if rng.chance(20) {
            for _ in 0..1 + rng.below(3) {
                let c = 1 + rng.below(data_cols as u64) as usize;
                v[c] = if c % 6 == 5 {
                    // longer on the right: different natural column widths per side
                    format!("{} {} {} (revised)", v[c], rng.pick(WORDS), rng.pick(WORDS))
                } else {
                    cell(&mut rng, c, r)
                };
            }
        }
        v.push(format!("R{}", rng.below(1000)));
        right.push(v);
    }
    for r in rows..rows + rows / 100 {
        let mut v = vec![format!("ID{:08}", r)];
        v.extend((1..=data_cols).map(|c| cell(&mut rng, c, r)));
        v.push(format!("R{}", rng.below(1000)));
        right.push(v);
    }
    for i in (1..right.len()).rev() {
        let j = rng.below(i as u64 + 1) as usize;
        right.swap(i, j);
    }

    for (name, h, data) in [("left.csv", &lh, &left), ("right.csv", &rh, &right)] {
        let path = out.join(name);
        let mut w = csv::Writer::from_path(&path).unwrap();
        w.write_record(h).unwrap();
        for row in data {
            w.write_record(row).unwrap();
        }
        w.flush().unwrap();
        eprintln!("wrote {} ({} rows)", path.display(), data.len());
    }
}
