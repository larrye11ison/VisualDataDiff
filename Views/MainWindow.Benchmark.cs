using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;

namespace VisualDataDiff.Views;

/// <summary>
/// Opt-in scroll benchmark, for comparing grid implementations on the same data:
///
///   set VDD_BENCH_SCROLL=10            (seconds of auto-scrolling)
///   set VDD_BENCH_OUT=C:\temp\bench.txt (optional; defaults to %TEMP%\vdd-bench.txt)
///   VisualDataDiff left.csv right.csv
///
/// Waits for the comparison to finish (accepting the Column Setup dialog), then scrolls
/// 3 rows down and 7 px right every frame, records frame-to-frame intervals, writes a
/// report and closes the window. Does nothing unless VDD_BENCH_SCROLL is set.
/// </summary>
public partial class MainWindow
{
	private void StartBenchmarkIfRequested()
	{
		var raw = Environment.GetEnvironmentVariable("VDD_BENCH_SCROLL");
		if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
		{
			return;
		}

		var outPath = Environment.GetEnvironmentVariable("VDD_BENCH_OUT") is { Length: > 0 } p
			? p
			: Path.Combine(Path.GetTempPath(), "vdd-bench.txt");
		var report = new List<string> { $"VisualDataDiff scroll benchmark {DateTime.Now:s}", $"files: {string.Join(" | ", StartupFiles)}" };
		var loadClock = Stopwatch.StartNew();

		var poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
		poll.Tick += (_, _) =>
		{
			if (_viewModel is null || _viewModel.IsBusy)
			{
				return;
			}

			if (_viewModel.IsColumnSettingsOpen)
			{
				if (_viewModel.ColumnSettingsOkCommand.CanExecute(null))
				{
					_viewModel.ColumnSettingsOkCommand.Execute(null);
				}

				return;
			}

			if (_viewModel.IsAnyOverlayOpen || _viewModel.DisplayRows.Count == 0 || !_viewModel.StatusText.StartsWith("Comparison complete", StringComparison.Ordinal))
			{
				return;
			}

			poll.Stop();
			GC.Collect();
			report.Add($"load+compare until grid populated: {loadClock.ElapsedMilliseconds} ms");
			report.Add($"status: {_viewModel.StatusText}");
			report.Add("column widths: " + string.Join(", ", Enumerable.Range(0, _viewModel.DisplayColumns.Count)
				.Select(c => $"{_viewModel.DisplayColumns[c].Name}={GetBenchColumnWidth(c):F0}")));
			report.Add($"working set after load:{Process.GetCurrentProcess().WorkingSet64 / 1_000_000} MB, managed heap: {GC.GetTotalMemory(false) / 1_000_000} MB");

			// Give the grid a moment to realize its first screen before timing scrolls.
			DispatcherTimer.RunOnce(() => RunScrollBenchmark(seconds, report, outPath), TimeSpan.FromSeconds(1.5));
		};
		poll.Start();
	}

	private void RunScrollBenchmark(double seconds, List<string> report, string outPath)
	{
		var intervals = new List<double>();
		var clock = Stopwatch.StartNew();
		TimeSpan? last = null;

		void OnFrame(TimeSpan t)
		{
			if (last is { } prev)
			{
				intervals.Add((t - prev).TotalMilliseconds);
			}

			last = t;

			if (clock.Elapsed.TotalSeconds >= seconds)
			{
				Finish();
				return;
			}

			BenchScrollBy(7, 3 * GetBenchRowHeight());
			RequestAnimationFrame(OnFrame);
		}

		void Finish()
		{
			intervals.Sort();
			double Pct(double q) => intervals.Count == 0 ? 0 : intervals[(int)((intervals.Count - 1) * q)];
			var avg = intervals.Count == 0 ? 0 : intervals.Average();
			report.Add($"frames: {intervals.Count} in {clock.Elapsed.TotalSeconds:F1} s  (~{(avg > 0 ? 1000 / avg : 0):F1} fps)");
			report.Add($"frame interval ms: avg={avg:F2} p50={Pct(0.5):F2} p95={Pct(0.95):F2} p99={Pct(0.99):F2} max={Pct(1):F2}");
			report.Add($"frames slower than 33 ms: {intervals.Count(x => x > 33.4)}, slower than 100 ms: {intervals.Count(x => x > 100)}");
			File.WriteAllLines(outPath, report);
			Close();
		}

		RequestAnimationFrame(OnFrame);
	}
}
