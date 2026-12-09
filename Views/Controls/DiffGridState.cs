using Avalonia;
using VisualDataDiff.ViewModels;

namespace VisualDataDiff.Views.Controls;

public sealed class DiffGridCellEventArgs(int rowIndex, int columnIndex, DiffGridPane pane) : EventArgs
{
	public int RowIndex { get; } = rowIndex;
	public int ColumnIndex { get; } = columnIndex;
	public DiffGridPane Pane { get; } = pane;
}

/// <summary>
/// The single source of truth shared by the left and right <see cref="DiffGridPane"/>s:
/// rows, columns, column widths, scroll offset and active cell. Because both panes paint
/// from this one object there is nothing to "synchronize" - they cannot drift apart,
/// whether by scrolling, resizing a column, or differing content widths.
/// </summary>
public sealed class DiffGridState
{
	public const double MinColumnWidth = 40;
	private const double MaxAutoColumnWidth = 600;
	private const int LongestValuesPerColumn = 6;

	private readonly List<DiffGridPane> _panes = [];
	private readonly Dictionary<int, double> _widthByOrdinal = [];
	private double[] _columnLeft = [0];
	private bool _widthsMeasured;

	public IReadOnlyList<DiffGridRowViewModel> Rows { get; private set; } = [];

	public IReadOnlyList<DisplayColumnViewModel> Columns { get; private set; } = [];

	public double RowHeight { get; private set; } = 22;

	public Vector Offset { get; private set; }

	public int ActiveRow { get; private set; } = -1;

	public int ActiveColumn { get; private set; } = -1;

	/// <summary>The smaller of the panes' body sizes; both panes scroll within it.</summary>
	public Size Viewport { get; private set; }

	public double ContentWidth => _columnLeft[^1];

	public double ContentHeight => Rows.Count * RowHeight;

	public Vector MaxOffset => new(
		Math.Max(0, ContentWidth - Viewport.Width),
		Math.Max(0, ContentHeight - Viewport.Height));

	/// <summary>Raised when the active cell changes (click or keyboard).</summary>
	public event EventHandler? ActiveCellChanged;

	/// <summary>Raised on double-click or Enter on a cell.</summary>
	public event EventHandler<DiffGridCellEventArgs>? CellActivated;

	/// <param name="newComparison">
	/// True when the rows come from a new comparison (re-measure every column, forget
	/// user-resized widths); false when the same result was merely re-filtered.
	/// </param>
	public void SetData(IReadOnlyList<DiffGridRowViewModel> rows, IReadOnlyList<DisplayColumnViewModel> columns, bool newComparison)
	{
		Rows = rows;
		Columns = columns;

		if (newComparison)
		{
			_widthByOrdinal.Clear();
		}

		_widthsMeasured = Columns.All(c => _widthByOrdinal.ContainsKey(c.Ordinal));
		EnsureColumnWidths();
		RebuildColumnLefts();

		// A new comparison means different data: an old row/column position would point at an unrelated cell.
		if (newComparison || ActiveRow >= Rows.Count || ActiveColumn >= Columns.Count)
		{
			ActiveRow = -1;
			ActiveColumn = -1;
			ActiveCellChanged?.Invoke(this, EventArgs.Empty);
		}

		Offset = Clamp(newComparison ? default : Offset);
		Invalidate();
	}

	public double ColumnLeft(int column) => _columnLeft[column];

	public double ColumnWidth(int column) => _columnLeft[column + 1] - _columnLeft[column];

	/// <summary>Index of the column containing content x-coordinate <paramref name="x"/>, or -1.</summary>
	public int ColumnAt(double x)
	{
		if (x < 0 || x >= ContentWidth)
		{
			return -1;
		}

		var index = Array.BinarySearch(_columnLeft, x);
		return index >= 0 ? index : ~index - 1;
	}

	public void SetColumnWidth(int column, double width)
	{
		if (column < 0 || column >= Columns.Count)
		{
			return;
		}

		_widthByOrdinal[Columns[column].Ordinal] = Math.Max(MinColumnWidth, Math.Round(width));
		RebuildColumnLefts();
		Offset = Clamp(Offset);
		Invalidate();
	}

	public void ScrollTo(Vector offset)
	{
		var clamped = Clamp(new Vector(Math.Round(offset.X), Math.Round(offset.Y)));
		if (clamped == Offset)
		{
			return;
		}

		Offset = clamped;
		Invalidate();
	}

	public void ScrollBy(Vector delta) => ScrollTo(Offset + delta);

	public void SetActiveCell(int row, int column, bool bringIntoView = true)
	{
		if (Rows.Count == 0 || Columns.Count == 0)
		{
			return;
		}

		row = Math.Clamp(row, 0, Rows.Count - 1);
		column = Math.Clamp(column, 0, Columns.Count - 1);

		if (bringIntoView)
		{
			BringIntoView(row, column);
		}

		if (row == ActiveRow && column == ActiveColumn)
		{
			return;
		}

		ActiveRow = row;
		ActiveColumn = column;
		Invalidate();
		ActiveCellChanged?.Invoke(this, EventArgs.Empty);
	}

	public void BringIntoView(int row, int column)
	{
		var x = Offset.X;
		var y = Offset.Y;

		var top = row * RowHeight;
		var bottom = top + RowHeight;
		if (top < y)
		{
			y = top;
		}
		else if (bottom > y + Viewport.Height)
		{
			y = bottom - Viewport.Height;
		}

		if (column >= 0 && column < Columns.Count)
		{
			var left = ColumnLeft(column);
			var right = left + ColumnWidth(column);
			if (left < x || right - left > Viewport.Width)
			{
				x = left;
			}
			else if (right > x + Viewport.Width)
			{
				x = right - Viewport.Width;
			}
		}

		ScrollTo(new Vector(x, y));
	}

	public int PageRowCount => Math.Max(1, (int)(Viewport.Height / RowHeight) - 1);

	internal void RaiseCellActivated(int row, int column, DiffGridPane pane)
		=> CellActivated?.Invoke(this, new DiffGridCellEventArgs(row, column, pane));

	internal void Register(DiffGridPane pane)
	{
		if (!_panes.Contains(pane))
		{
			_panes.Add(pane);
		}

		if (!_widthsMeasured)
		{
			EnsureColumnWidths();
			Invalidate();
		}
	}

	internal void Unregister(DiffGridPane pane)
	{
		_panes.Remove(pane);
		UpdateViewport();
	}

	internal void SetRowHeight(double rowHeight)
	{
		if (Math.Abs(rowHeight - RowHeight) < 0.01)
		{
			return;
		}

		RowHeight = rowHeight;
		UpdateViewport(); // the header height (and so each pane's body height) follows the row height
		Offset = Clamp(Offset);
		Invalidate();
	}

	internal void UpdateViewport()
	{
		var sizes = _panes.Select(p => p.BodySize).Where(s => s.Width > 0 && s.Height > 0).ToArray();
		var viewport = sizes.Length == 0
			? default
			: new Size(sizes.Min(s => s.Width), sizes.Min(s => s.Height));

		if (viewport == Viewport)
		{
			return;
		}

		Viewport = viewport;
		Offset = Clamp(Offset);
		Invalidate();
	}

	/// <summary>
	/// Measures every not-yet-sized column with the real font, over BOTH sides, so one
	/// width fits both. Only the few longest values per column (by character count) are
	/// actually laid out, which keeps this cheap even for millions of cells.
	/// </summary>
	private void EnsureColumnWidths()
	{
		// Measuring needs a pane's resolved font; with no pane attached yet, Register() retries.
		if (_widthsMeasured || _panes.FirstOrDefault() is not { } measurer)
		{
			return;
		}

		Func<string, double> measureCell = measurer.MeasureCellText;
		Func<string, double> measureHeader = measurer.MeasureHeaderText;
		const double padding = DiffGridPane.ColumnTextPadding;

		var pending = Enumerable.Range(0, Columns.Count)
			.Where(c => !_widthByOrdinal.ContainsKey(Columns[c].Ordinal))
			.ToArray();

		var candidates = new string[pending.Length][];
		var rows = Rows;
		Parallel.For(0, pending.Length, i =>
		{
			var ordinal = Columns[pending[i]].Ordinal;
			var top = new List<string>(LongestValuesPerColumn + 1);

			void Consider(string? value)
			{
				if (string.IsNullOrEmpty(value) || (top.Count == LongestValuesPerColumn && value.Length <= top[^1].Length))
				{
					return;
				}

				var at = top.FindIndex(x => x.Length < value.Length);
				top.Insert(at < 0 ? top.Count : at, value);
				if (top.Count > LongestValuesPerColumn)
				{
					top.RemoveAt(top.Count - 1);
				}
			}

			for (var r = 0; r < rows.Count; r++)
			{
				var cells = rows[r].Row.Cells;
				if (ordinal < cells.Count)
				{
					Consider(cells[ordinal].LeftValue);
					Consider(cells[ordinal].RightValue);
				}
			}

			candidates[i] = [.. top];
		});

		for (var i = 0; i < pending.Length; i++)
		{
			var column = Columns[pending[i]];
			var width = measureHeader(HeaderText(column));
			foreach (var value in candidates[i])
			{
				width = Math.Max(width, measureCell(value));
			}

			_widthByOrdinal[column.Ordinal] = Math.Ceiling(Math.Clamp(width + padding, MinColumnWidth, MaxAutoColumnWidth));
		}

		_widthsMeasured = true;
		RebuildColumnLefts();
		Offset = Clamp(Offset);
	}

	internal static string HeaderText(DisplayColumnViewModel column) => column.IsKey ? $"{column.Name} (key)" : column.Name;

	private void RebuildColumnLefts()
	{
		var lefts = new double[Columns.Count + 1];
		for (var c = 0; c < Columns.Count; c++)
		{
			lefts[c + 1] = lefts[c] + (_widthByOrdinal.TryGetValue(Columns[c].Ordinal, out var w) ? w : 120);
		}

		_columnLeft = lefts;
	}

	private Vector Clamp(Vector offset)
	{
		var max = MaxOffset;
		return new Vector(Math.Clamp(offset.X, 0, max.X), Math.Clamp(offset.Y, 0, max.Y));
	}

	private void Invalidate()
	{
		foreach (var pane in _panes)
		{
			pane.InvalidateVisual();
		}
	}
}
