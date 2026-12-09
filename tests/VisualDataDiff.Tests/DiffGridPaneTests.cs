using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using VisualDataDiff.Models;
using VisualDataDiff.ViewModels;
using VisualDataDiff.Views.Controls;
using Xunit;

namespace VisualDataDiff.Tests;

/// <summary>
/// Drives the real left/right <see cref="DiffGridPane"/>s with simulated input in a headless window.
/// </summary>
public sealed class DiffGridPaneTests
{
	private const int RowCount = 200;
	private static readonly string LongRightOnlyValue = new('W', 40);

	private sealed record Harness(Window Window, DiffGridPane Left, DiffGridPane Right, DiffGridState State)
	{
		/// <summary>Window coordinates of the centre of a body cell in the given pane.</summary>
		public Point CellCenter(DiffGridPane pane, int row, int column)
		{
			var x = State.ColumnLeft(column) - State.Offset.X + State.ColumnWidth(column) / 2;
			var y = HeaderHeight + row * State.RowHeight - State.Offset.Y + State.RowHeight / 2;
			return pane.TranslatePoint(new Point(x, y), Window)!.Value;
		}

		/// <summary>Window coordinates of the header boundary to the right of a column.</summary>
		public Point HeaderBoundary(DiffGridPane pane, int column)
		{
			var x = State.ColumnLeft(column) + State.ColumnWidth(column) - State.Offset.X - 1;
			return pane.TranslatePoint(new Point(x, HeaderHeight / 2), Window)!.Value;
		}

		public double HeaderHeight => State.RowHeight + 2;

		public void Pump()
		{
			Dispatcher.UIThread.RunJobs();
			Window.CaptureRenderedFrame(); // runs Render() for real; throws if rendering is broken
		}
	}

	private static Harness CreateHarness(Action<DiffGridState>? configure = null)
	{
		var state = new DiffGridState();
		var left = new DiffGridPane { State = state };
		var right = new DiffGridPane { State = state, IsRightSide = true };
		Grid.SetColumn(right, 1);

		var window = new Window
		{
			Width = 1000,
			Height = 400,
			Content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Children = { left, right } }
		};
		window.Show();
		Dispatcher.UIThread.RunJobs();

		var columns = new[]
		{
			new DisplayColumnViewModel { Ordinal = 0, Name = "Id", IsKey = true, IsIgnored = false, HasDifferences = false },
			new DisplayColumnViewModel { Ordinal = 1, Name = "Short", IsKey = false, IsIgnored = false, HasDifferences = true },
			new DisplayColumnViewModel { Ordinal = 2, Name = "Long", IsKey = false, IsIgnored = false, HasDifferences = true },
			new DisplayColumnViewModel { Ordinal = 3, Name = "Extra", IsKey = false, IsIgnored = false, HasDifferences = false },
		};

		var rows = Enumerable.Range(0, RowCount).Select(i => new DiffGridRowViewModel(new DiffRow
		{
			LeftRowIndex = i == 5 ? null : i,
			RightRowIndex = i == 6 ? null : i,
			IsLeftOrphan = i == 6,
			IsRightOrphan = i == 5,
			HasDifferences = i is 3 or 5 or 6,
			Cells =
			[
				new DiffCell { Ordinal = 0, LeftValue = $"{i}", RightValue = $"{i}", IsDifferent = false },
				new DiffCell { Ordinal = 1, LeftValue = "a", RightValue = i == 3 ? "b" : "a", IsDifferent = i == 3 },
				// The long value exists only on the RIGHT side - the shared width must still fit it.
				new DiffCell { Ordinal = 2, LeftValue = "x", RightValue = i == 3 ? LongRightOnlyValue : "x", IsDifferent = i == 3 },
				new DiffCell { Ordinal = 3, LeftValue = "e", RightValue = "e", IsDifferent = false },
			]
		})).ToArray();

		state.SetData(rows, columns, newComparison: true);
		configure?.Invoke(state);
		var harness = new Harness(window, left, right, state);
		harness.Pump();
		return harness;
	}

	[AvaloniaFact]
	public void Column_width_fits_the_longest_value_from_either_side()
	{
		var h = CreateHarness();

		var longWidth = h.State.ColumnWidth(2);
		var shortWidth = h.State.ColumnWidth(1);
		Assert.True(longWidth > shortWidth * 3, $"long={longWidth}, short={shortWidth}");
		Assert.True(longWidth >= h.Right.MeasureCellText(LongRightOnlyValue), "width must fit the right-only long value");
	}

	[AvaloniaFact]
	public void Wheel_over_either_pane_scrolls_the_one_shared_offset()
	{
		var h = CreateHarness();
		Assert.Equal(0, h.State.Offset.Y);

		Point Middle(DiffGridPane pane) => pane.TranslatePoint(new Point(pane.Bounds.Width / 2, pane.Bounds.Height / 2), h.Window)!.Value;

		h.Window.MouseWheel(Middle(h.Right), new Vector(0, -1));
		h.Pump();
		Assert.True(h.State.Offset.Y > 0);

		var afterRight = h.State.Offset.Y;
		h.Window.MouseWheel(Middle(h.Left), new Vector(0, -1));
		h.Pump();
		Assert.True(h.State.Offset.Y > afterRight);
	}

	[AvaloniaFact]
	public void Shift_wheel_scrolls_horizontally()
	{
		var h = CreateHarness(s => s.SetColumnWidth(3, 900)); // force horizontal overflow
		h.Window.MouseWheel(h.CellCenter(h.Left, 0, 0), new Vector(0, -1), RawInputModifiers.Shift);
		h.Pump();
		Assert.True(h.State.Offset.X > 0);
		Assert.Equal(0, h.State.Offset.Y);
	}

	[AvaloniaFact]
	public void Clicking_a_cell_in_either_pane_sets_the_shared_active_cell()
	{
		var h = CreateHarness();

		var p = h.CellCenter(h.Right, 4, 2);
		h.Window.MouseDown(p, MouseButton.Left);
		h.Window.MouseUp(p, MouseButton.Left);
		h.Pump();

		Assert.Equal(4, h.State.ActiveRow);
		Assert.Equal(2, h.State.ActiveColumn);
	}

	[AvaloniaFact]
	public void Keyboard_navigation_moves_the_active_cell_and_scrolls_it_into_view()
	{
		var h = CreateHarness();
		var p = h.CellCenter(h.Left, 0, 0);
		h.Window.MouseDown(p, MouseButton.Left);
		h.Window.MouseUp(p, MouseButton.Left);

		h.Window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
		h.Window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
		Assert.Equal((1, 1), (h.State.ActiveRow, h.State.ActiveColumn));

		h.Window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
		Assert.Equal(3, h.State.ActiveColumn);

		h.Window.KeyPress(Key.End, RawInputModifiers.Control, PhysicalKey.End, null);
		h.Pump();
		Assert.Equal(RowCount - 1, h.State.ActiveRow);
		Assert.Equal(h.State.MaxOffset.Y, h.State.Offset.Y); // last row scrolled into view

		h.Window.KeyPress(Key.PageUp, RawInputModifiers.None, PhysicalKey.PageUp, null);
		Assert.Equal(RowCount - 1 - h.State.PageRowCount, h.State.ActiveRow);
	}

	[AvaloniaFact]
	public void Enter_and_double_click_raise_CellActivated()
	{
		var h = CreateHarness();
		var activations = new List<(int Row, int Column, bool Right)>();
		h.State.CellActivated += (_, e) => activations.Add((e.RowIndex, e.ColumnIndex, e.Pane == h.Right));

		var p = h.CellCenter(h.Right, 2, 1);
		h.Window.MouseDown(p, MouseButton.Left);
		h.Window.MouseUp(p, MouseButton.Left);
		h.Window.MouseDown(p, MouseButton.Left);
		h.Window.MouseUp(p, MouseButton.Left);
		Assert.Contains((2, 1, true), activations);

		activations.Clear();
		h.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
		Assert.Equal([(2, 1, true)], activations);
	}

	[AvaloniaFact]
	public void Dragging_a_header_boundary_on_one_side_resizes_the_column_on_both_sides()
	{
		var h = CreateHarness();
		var before = h.State.ColumnWidth(1);
		var nextLeftBefore = h.State.ColumnLeft(2);

		var start = h.HeaderBoundary(h.Right, 1);
		h.Window.MouseDown(start, MouseButton.Left);
		h.Window.MouseMove(start + new Point(60, 0));
		h.Window.MouseUp(start + new Point(60, 0), MouseButton.Left);
		h.Pump();

		Assert.Equal(before + 60, h.State.ColumnWidth(1), 0.5);
		Assert.Equal(nextLeftBefore + 60, h.State.ColumnLeft(2), 0.5);
	}

	[AvaloniaFact]
	public void Refiltering_keeps_user_widths_but_a_new_comparison_remeasures()
	{
		var h = CreateHarness();
		var measured = h.State.ColumnWidth(1);
		h.State.SetColumnWidth(1, measured + 100);

		h.State.SetData(h.State.Rows.Take(10).ToArray(), h.State.Columns, newComparison: false);
		Assert.Equal(measured + 100, h.State.ColumnWidth(1));

		h.State.SetData(h.State.Rows, h.State.Columns, newComparison: true);
		Assert.Equal(measured, h.State.ColumnWidth(1));
	}

	[AvaloniaFact]
	public void Dragging_the_vertical_scrollbar_scrolls_both_panes()
	{
		var h = CreateHarness();
		var paneBounds = h.Left.Bounds;
		// Vertical scrollbar of the left pane: rightmost 12px, just below the header.
		var grab = h.Left.TranslatePoint(new Point(paneBounds.Width - 6, h.HeaderHeight + 5), h.Window)!.Value;
		h.Window.MouseDown(grab, MouseButton.Left);
		h.Window.MouseMove(grab + new Point(0, 100));
		h.Window.MouseUp(grab + new Point(0, 100), MouseButton.Left);
		h.Pump();

		Assert.True(h.State.Offset.Y > 0);
	}
}
