using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using VisualDataDiff.Utilities;

namespace VisualDataDiff.Views.Controls;

/// <summary>
/// One side (left or right) of the side-by-side diff grid. A custom-drawn, read-only grid:
/// each frame it paints only the visible cells straight from the diff rows - no per-cell
/// controls, no templates, no layout pass. All scroll / width / selection state lives in
/// the <see cref="DiffGridState"/> shared with the other side.
/// </summary>
public sealed class DiffGridPane : Control
{
	public static readonly StyledProperty<bool> IsRightSideProperty =
		AvaloniaProperty.Register<DiffGridPane, bool>(nameof(IsRightSide));

	private const double ScrollBarSize = 12;
	private const double CellPaddingX = 5;
	private const double ResizeGrip = 4;
	private const int TextCacheLimit = 20_000;

	private static readonly IBrush BodyBackground = new ImmutableSolidColorBrush(Color.Parse("#FF1B1B1C"));
	private static readonly IBrush HeaderBackground = new ImmutableSolidColorBrush(Color.Parse("#FF2D2D30"));
	private static readonly IBrush ActiveHeaderBackground = new ImmutableSolidColorBrush(Color.Parse("#FF3F3F46"));
	private static readonly IBrush ScrollTrack = new ImmutableSolidColorBrush(Color.Parse("#FF1E1E1E"));
	private static readonly IBrush ScrollThumb = new ImmutableSolidColorBrush(Color.Parse("#FF686868"));
	private static readonly IBrush ScrollThumbActive = new ImmutableSolidColorBrush(Color.Parse("#FF9E9E9E"));
	private static readonly IPen GridPen = new ImmutablePen((IImmutableBrush)DiffPalette.GridLine, 1);
	private static readonly IPen ActiveCellPen = new ImmutablePen((IImmutableBrush)DiffPalette.ActiveCellBorder, 2);
	private static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);

	private readonly Dictionary<(string Text, IBrush Brush), FormattedText> _cellText = [];
	private readonly Dictionary<(string Text, IBrush Brush), FormattedText> _headerText = [];
	private DiffGridState? _state;
	private Typeface _typeface;
	private Typeface _headerTypeface;
	private double _fontSize;
	private bool _fontResolved;

	private DragMode _drag;
	private Point _dragStart;
	private Vector _dragStartOffset;
	private int _resizeColumn = -1;
	private double _resizeStartWidth;
	private bool _hoverVBar;
	private bool _hoverHBar;

	private enum DragMode
	{
		None,
		Resize,
		VerticalThumb,
		HorizontalThumb
	}

	public DiffGridPane()
	{
		Focusable = true;
		ClipToBounds = true;
	}

	public bool IsRightSide
	{
		get => GetValue(IsRightSideProperty);
		set => SetValue(IsRightSideProperty, value);
	}

	public DiffGridState? State
	{
		get => _state;
		set
		{
			if (ReferenceEquals(_state, value))
			{
				return;
			}

			_state?.Unregister(this);
			_state = value;
			if (_state is not null && VisualRoot is not null)
			{
				ApplyFontToState();
				_state.Register(this);
				_state.UpdateViewport();
			}

			InvalidateVisual();
		}
	}

	private double RowHeight => _state?.RowHeight ?? 22;

	private double HeaderHeight => RowHeight + 2;

	internal Size BodySize => new(
		Math.Max(0, Bounds.Width - ScrollBarSize),
		Math.Max(0, Bounds.Height - HeaderHeight - ScrollBarSize));

	private Rect HeaderRect => new(0, 0, BodySize.Width, HeaderHeight);

	private Rect BodyRect => new(new Point(0, HeaderHeight), BodySize);

	private Rect VBarRect => new(BodySize.Width, HeaderHeight, ScrollBarSize, BodySize.Height);

	private Rect HBarRect => new(0, HeaderHeight + BodySize.Height, BodySize.Width, ScrollBarSize);

	protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnAttachedToVisualTree(e);
		ApplyFontToState();
		_state?.Register(this);
		_state?.UpdateViewport();
	}

	protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
	{
		base.OnDetachedFromVisualTree(e);
		_state?.Unregister(this);
	}

	protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
	{
		base.OnPropertyChanged(change);
		if (change.Property == TextElement.FontFamilyProperty || change.Property == TextElement.FontSizeProperty)
		{
			_fontResolved = false;
			if (VisualRoot is not null)
			{
				ApplyFontToState();
			}
		}
	}

	/// <summary>Width of a cell value / header in the grid's font. Used by the shared state to size columns.</summary>
	internal double MeasureCellText(string text)
	{
		EnsureFont();
		return CellText(text, DiffPalette.NormalText).WidthIncludingTrailingWhitespace;
	}

	internal double MeasureHeaderText(string text)
	{
		EnsureFont();
		return HeaderText(text, DiffPalette.NormalText).WidthIncludingTrailingWhitespace;
	}

	internal const double ColumnTextPadding = 2 * CellPaddingX + 2;

	protected override Size MeasureOverride(Size availableSize) => default;

	protected override void OnSizeChanged(SizeChangedEventArgs e)
	{
		base.OnSizeChanged(e);
		_state?.UpdateViewport();
	}

	// ---------------------------------------------------------------- painting

	public override void Render(DrawingContext context)
	{
		var state = _state;
		context.FillRectangle(BodyBackground, new Rect(Bounds.Size));
		if (state is null)
		{
			return;
		}

		// Nothing in here may change state that invalidates visuals: Avalonia forbids that mid-render.
		EnsureFont();

		var rows = state.Rows;
		var columns = state.Columns;
		var offset = state.Offset;
		var body = BodyRect;
		var rowHeight = RowHeight;
		var isLeft = !IsRightSide;

		var firstColumn = Math.Max(0, state.ColumnAt(offset.X));
		var lastColumn = state.ColumnAt(offset.X + body.Width);
		lastColumn = lastColumn < 0 ? columns.Count - 1 : lastColumn;
		var firstRow = (int)(offset.Y / rowHeight);
		var lastRow = Math.Min(rows.Count - 1, (int)((offset.Y + body.Height) / rowHeight));

		// --- body ---
		using (context.PushClip(body))
		{
			for (var r = firstRow; r <= lastRow; r++)
			{
				var row = rows[r].Row;
				var y = body.Y + r * rowHeight - offset.Y;

				for (var c = firstColumn; c <= lastColumn && c < columns.Count; c++)
				{
					var ordinal = columns[c].Ordinal;
					if (ordinal < 0 || ordinal >= row.Cells.Count)
					{
						continue;
					}

					var cellRect = new Rect(body.X + state.ColumnLeft(c) - offset.X, y, state.ColumnWidth(c), rowHeight);
					var cell = DiffGridCellFactory.GetVisual(row, row.Cells[ordinal], isLeft);

					if (DiffPalette.BackgroundFor(cell) is { } background)
					{
						context.FillRectangle(background, cellRect);
					}

					if (cell.Value.Length == 0)
					{
						continue;
					}

					var text = CellText(cell.Value, DiffPalette.TextFor(cell));
					var origin = new Point(cellRect.X + CellPaddingX, y + (rowHeight - text.Height) / 2);
					if (text.WidthIncludingTrailingWhitespace > cellRect.Width - 2 * CellPaddingX)
					{
						using (context.PushClip(new Rect(cellRect.X, cellRect.Y, cellRect.Width - CellPaddingX + 1, cellRect.Height)))
						{
							context.DrawText(text, origin);
						}
					}
					else
					{
						context.DrawText(text, origin);
					}
				}
			}

			// One grid line per visible column/row instead of a border per cell.
			var contentBottom = Math.Min(body.Bottom, body.Y + rows.Count * rowHeight - offset.Y);
			var contentRight = Math.Min(body.Right, body.X + state.ContentWidth - offset.X);
			for (var c = firstColumn; c <= lastColumn && c < columns.Count; c++)
			{
				var x = Math.Floor(body.X + state.ColumnLeft(c) + state.ColumnWidth(c) - offset.X) - 0.5;
				context.DrawLine(GridPen, new Point(x, body.Y), new Point(x, contentBottom));
			}

			for (var r = firstRow; r <= lastRow; r++)
			{
				var y = Math.Floor(body.Y + (r + 1) * rowHeight - offset.Y) - 0.5;
				context.DrawLine(GridPen, new Point(body.X, y), new Point(contentRight, y));
			}

			if (state.ActiveRow >= 0 && state.ActiveColumn >= 0 && state.ActiveColumn < columns.Count)
			{
				var active = new Rect(
					body.X + state.ColumnLeft(state.ActiveColumn) - offset.X,
					body.Y + state.ActiveRow * rowHeight - offset.Y,
					state.ColumnWidth(state.ActiveColumn),
					rowHeight);
				context.DrawRectangle(null, ActiveCellPen, active.Deflate(1));
			}
		}

		// --- header ---
		var header = HeaderRect;
		context.FillRectangle(HeaderBackground, header);
		using (context.PushClip(header))
		{
			for (var c = firstColumn; c <= lastColumn && c < columns.Count; c++)
			{
				var column = columns[c];
				var cellRect = new Rect(header.X + state.ColumnLeft(c) - offset.X, header.Y, state.ColumnWidth(c), header.Height);
				if (c == state.ActiveColumn)
				{
					context.FillRectangle(ActiveHeaderBackground, cellRect);
				}

				var brush = column.HasDifferences ? DiffPalette.DifferenceText : DiffPalette.NormalText;
				var text = HeaderText(DiffGridState.HeaderText(column), brush);
				using (context.PushClip(new Rect(cellRect.X, cellRect.Y, cellRect.Width - CellPaddingX + 1, cellRect.Height)))
				{
					context.DrawText(text, new Point(cellRect.X + CellPaddingX, (header.Height - text.Height) / 2));
				}

				var x = Math.Floor(cellRect.Right) - 0.5;
				context.DrawLine(GridPen, new Point(x, header.Y), new Point(x, header.Bottom));
			}
		}

		// --- scroll bars (driven by the shared offset, so both panes' bars always agree) ---
		context.FillRectangle(ScrollTrack, VBarRect);
		context.FillRectangle(ScrollTrack, HBarRect);
		context.FillRectangle(HeaderBackground, new Rect(BodySize.Width, 0, ScrollBarSize, HeaderHeight));
		context.FillRectangle(ScrollTrack, new Rect(BodySize.Width, HBarRect.Y, ScrollBarSize, ScrollBarSize));
		if (GetThumb(vertical: true) is { } vThumb)
		{
			var brush = _drag == DragMode.VerticalThumb || _hoverVBar ? ScrollThumbActive : ScrollThumb;
			context.DrawRectangle(brush, null, new RoundedRect(vThumb.Deflate(new Thickness(2, 0)), 4));
		}

		if (GetThumb(vertical: false) is { } hThumb)
		{
			var brush = _drag == DragMode.HorizontalThumb || _hoverHBar ? ScrollThumbActive : ScrollThumb;
			context.DrawRectangle(brush, null, new RoundedRect(hThumb.Deflate(new Thickness(0, 2)), 4));
		}
	}

	/// <summary>Resolves the typeface from inherited font properties. Pure: safe to call during Render.</summary>
	private void EnsureFont()
	{
		if (_fontResolved)
		{
			return;
		}

		var family = GetValue(TextElement.FontFamilyProperty);
		_fontSize = GetValue(TextElement.FontSizeProperty);
		_typeface = new Typeface(family);
		_headerTypeface = new Typeface(family, FontStyle.Normal, FontWeight.SemiBold);
		_cellText.Clear();
		_headerText.Clear();
		_fontResolved = true;
	}

	/// <summary>Pushes font-derived metrics (row height) into the shared state. Never call during Render.</summary>
	private void ApplyFontToState()
	{
		EnsureFont();
		_state?.SetRowHeight(Math.Ceiling(CellText("Ag", DiffPalette.NormalText).Height + 8));
	}

	private FormattedText CellText(string text, IBrush brush)
		=> GetText(_cellText, text, brush, _typeface);

	private FormattedText HeaderText(string text, IBrush brush)
		=> GetText(_headerText, text, brush, _headerTypeface);

	private FormattedText GetText(Dictionary<(string, IBrush), FormattedText> cache, string text, IBrush brush, Typeface typeface)
	{
		if (cache.TryGetValue((text, brush), out var formatted))
		{
			return formatted;
		}

		if (cache.Count >= TextCacheLimit)
		{
			cache.Clear();
		}

		formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, _fontSize, brush)
		{
			MaxLineCount = 1
		};
		cache[(text, brush)] = formatted;
		return formatted;
	}

	/// <summary>Thumb rectangle in control coordinates, or null when everything fits.</summary>
	private Rect? GetThumb(bool vertical)
	{
		if (_state is null)
		{
			return null;
		}

		var (track, content, viewport, offset) = vertical
			? (VBarRect, _state.ContentHeight, _state.Viewport.Height, _state.Offset.Y)
			: (HBarRect, _state.ContentWidth, _state.Viewport.Width, _state.Offset.X);

		var length = vertical ? track.Height : track.Width;
		if (content <= viewport || length <= 0)
		{
			return null;
		}

		var thumbLength = Math.Min(length, Math.Max(24, length * viewport / content));
		var maxOffset = content - viewport;
		var thumbStart = offset / maxOffset * (length - thumbLength);
		return vertical
			? new Rect(track.X, track.Y + thumbStart, track.Width, thumbLength)
			: new Rect(track.X + thumbStart, track.Y, thumbLength, track.Height);
	}

	/// <summary>Content pixels scrolled per pixel of thumb movement.</summary>
	private double ThumbRatio(bool vertical)
	{
		if (_state is null || GetThumb(vertical) is not { } thumb)
		{
			return 0;
		}

		var (length, thumbLength, maxOffset) = vertical
			? (VBarRect.Height, thumb.Height, _state.MaxOffset.Y)
			: (HBarRect.Width, thumb.Width, _state.MaxOffset.X);
		return maxOffset / Math.Max(1, length - thumbLength);
	}

	// ---------------------------------------------------------------- input

	private int HitResizeHandle(Point p)
	{
		if (_state is null || !HeaderRect.Contains(p))
		{
			return -1;
		}

		var x = p.X + _state.Offset.X;
		var column = _state.ColumnAt(x);
		// Prefer the boundary on the right of the hovered column; near its left edge, the previous column's.
		if (column >= 0 && _state.ColumnLeft(column) + _state.ColumnWidth(column) - x <= ResizeGrip)
		{
			return column;
		}

		if (column > 0 && x - _state.ColumnLeft(column) <= ResizeGrip)
		{
			return column - 1;
		}

		if (column < 0 && _state.Columns.Count > 0 && x - _state.ContentWidth <= ResizeGrip)
		{
			return _state.Columns.Count - 1;
		}

		return -1;
	}

	protected override void OnPointerPressed(PointerPressedEventArgs e)
	{
		base.OnPointerPressed(e);
		var state = _state;
		if (state is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
		{
			return;
		}

		Focus();
		var p = e.GetPosition(this);
		_dragStart = p;
		_dragStartOffset = state.Offset;

		if (VBarRect.Contains(p) || HBarRect.Contains(p))
		{
			var vertical = VBarRect.Contains(p);
			if (GetThumb(vertical) is { } thumb && !thumb.Contains(p))
			{
				// Jump so the thumb centers on the pointer, then keep dragging from there.
				var ratio = ThumbRatio(vertical);
				var target = vertical
					? new Vector(state.Offset.X, (p.Y - VBarRect.Y - thumb.Height / 2) * ratio)
					: new Vector((p.X - HBarRect.X - thumb.Width / 2) * ratio, state.Offset.Y);
				state.ScrollTo(target);
				_dragStartOffset = state.Offset;
			}

			_drag = vertical ? DragMode.VerticalThumb : DragMode.HorizontalThumb;
			e.Pointer.Capture(this);
			e.Handled = true;
			return;
		}

		var resize = HitResizeHandle(p);
		if (resize >= 0)
		{
			_drag = DragMode.Resize;
			_resizeColumn = resize;
			_resizeStartWidth = state.ColumnWidth(resize);
			e.Pointer.Capture(this);
			e.Handled = true;
			return;
		}

		if (BodyRect.Contains(p))
		{
			var row = (int)((p.Y - HeaderHeight + state.Offset.Y) / RowHeight);
			var column = state.ColumnAt(p.X + state.Offset.X);
			if (row >= 0 && row < state.Rows.Count && column >= 0)
			{
				state.SetActiveCell(row, column);
				if (e.ClickCount == 2)
				{
					state.RaiseCellActivated(row, column, this);
				}
			}

			e.Handled = true;
		}
	}

	protected override void OnPointerMoved(PointerEventArgs e)
	{
		base.OnPointerMoved(e);
		var state = _state;
		if (state is null)
		{
			return;
		}

		var p = e.GetPosition(this);
		switch (_drag)
		{
			case DragMode.Resize:
				state.SetColumnWidth(_resizeColumn, _resizeStartWidth + (p.X - _dragStart.X));
				return;

			case DragMode.VerticalThumb:
				state.ScrollTo(new Vector(_dragStartOffset.X, _dragStartOffset.Y + (p.Y - _dragStart.Y) * ThumbRatio(vertical: true)));
				return;

			case DragMode.HorizontalThumb:
				state.ScrollTo(new Vector(_dragStartOffset.X + (p.X - _dragStart.X) * ThumbRatio(vertical: false), _dragStartOffset.Y));
				return;
		}

		Cursor = HitResizeHandle(p) >= 0 ? ResizeCursor : null;

		var hoverV = VBarRect.Contains(p);
		var hoverH = HBarRect.Contains(p);
		if (hoverV != _hoverVBar || hoverH != _hoverHBar)
		{
			_hoverVBar = hoverV;
			_hoverHBar = hoverH;
			InvalidateVisual();
		}
	}

	protected override void OnPointerExited(PointerEventArgs e)
	{
		base.OnPointerExited(e);
		if (_hoverVBar || _hoverHBar)
		{
			_hoverVBar = _hoverHBar = false;
			InvalidateVisual();
		}
	}

	protected override void OnPointerReleased(PointerReleasedEventArgs e)
	{
		base.OnPointerReleased(e);
		if (_drag != DragMode.None)
		{
			_drag = DragMode.None;
			e.Pointer.Capture(null);
			InvalidateVisual();
		}
	}

	protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
	{
		base.OnPointerCaptureLost(e);
		_drag = DragMode.None;
	}

	protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
	{
		base.OnPointerWheelChanged(e);
		if (_state is null)
		{
			return;
		}

		var delta = e.Delta;
		if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && delta.X == 0)
		{
			delta = new Vector(delta.Y, 0);
		}

		_state.ScrollBy(new Vector(-delta.X * 48, -delta.Y * RowHeight * 3));
		e.Handled = true;
	}

	protected override void OnKeyDown(KeyEventArgs e)
	{
		base.OnKeyDown(e);
		var state = _state;
		if (state is null || e.Handled || state.Rows.Count == 0 || state.Columns.Count == 0)
		{
			return;
		}

		var row = Math.Max(0, state.ActiveRow);
		var column = Math.Max(0, state.ActiveColumn);
		var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);

		switch (e.Key)
		{
			case Key.Up: row--; break;
			case Key.Down: row++; break;
			case Key.Left: column--; break;
			case Key.Right: column++; break;
			case Key.PageUp: row -= state.PageRowCount; break;
			case Key.PageDown: row += state.PageRowCount; break;
			case Key.Home when ctrl: row = 0; break;
			case Key.End when ctrl: row = state.Rows.Count - 1; break;
			case Key.Home: column = 0; break;
			case Key.End: column = state.Columns.Count - 1; break;
			case Key.Enter when state.ActiveRow >= 0:
				state.RaiseCellActivated(state.ActiveRow, state.ActiveColumn, this);
				e.Handled = true;
				return;
			default:
				return;
		}

		state.SetActiveCell(row, column);
		e.Handled = true;
	}
}
