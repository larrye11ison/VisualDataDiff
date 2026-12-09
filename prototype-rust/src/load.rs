//! Delimited-text loading into a compact, row-major string arena.
//!
//! Every cell is a slice of one big `String`, addressed via a `u32` offset table.
//! That's ~4 bytes of overhead per cell instead of a heap-allocated string per cell,
//! which matters at 200k rows x 40 columns x 2 sides (16M cells).

use std::error::Error;
use std::path::Path;

pub struct Table {
    pub headers: Vec<String>,
    pub ncols: usize,
    pub nrows: usize,
    buf: String,
    offs: Vec<u32>,
}

impl Table {
    pub fn load(path: &Path) -> Result<Table, Box<dyn Error + Send + Sync>> {
        let mut rdr = csv::ReaderBuilder::new()
            .flexible(true)
            .has_headers(true)
            .from_path(path)?;
        let headers: Vec<String> = rdr.headers()?.iter().map(str::to_string).collect();
        let ncols = headers.len();

        let file_len = std::fs::metadata(path).map(|m| m.len() as usize).unwrap_or(0);
        let mut buf = String::with_capacity(file_len);
        let mut offs = Vec::with_capacity(file_len / 8);
        offs.push(0u32);

        let mut rec = csv::StringRecord::new();
        let mut nrows = 0usize;
        while rdr.read_record(&mut rec)? {
            for c in 0..ncols {
                buf.push_str(rec.get(c).unwrap_or(""));
                offs.push(u32::try_from(buf.len()).map_err(|_| "file too large for prototype (>4GB)")?);
            }
            nrows += 1;
        }

        Ok(Table { headers, ncols, nrows, buf, offs })
    }

    #[inline]
    pub fn cell(&self, row: usize, col: usize) -> &str {
        let i = row * self.ncols + col;
        &self.buf[self.offs[i] as usize..self.offs[i + 1] as usize]
    }

    pub fn heap_bytes(&self) -> usize {
        self.buf.capacity() + self.offs.capacity() * 4
    }
}
