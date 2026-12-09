using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VisualDataDiff.Models;
using VisualDataDiff.Utilities;
using VisualDataDiff.ViewModels;
using VisualDataDiff.Views.Controls;

namespace VisualDataDiff.Views;

public partial class MainWindow : Window
{
	private const string DiffCellTemplateKey = "DiffCellTemplate";

	private static readonly DiffGridCellViewModel EmptyCell = new()
	{
		Value = string.Empty,
		IsDifferent = false,
		IsOrphanPlaceholder = false,
		IsOrphanRowData = false,
		IsActualDifference = false
	};

	/// <summary>Rows, columns, widths, scroll offset and active cell shared by both grid panes.</summary>
	private readonly DiffGridState _gridState = new();
	private MainWindowViewModel? _viewModel;
	private bool _rebuildScheduled;
	private int _lastComparisonVersion = -1;
	private DiffGridPane? _pivotReturnPane;

	public MainWindow()
	{
		InitializeComponent();

		// Used by the pivot view's per-column cells (the main grid paints its cells directly).
		Resources[DiffCellTemplateKey] = new FuncDataTemplate<DiffGridCellViewModel>((cell, _) =>
		{
			var effective = cell ?? EmptyCell;
			return CreateCellElement(effective);
		});

		LeftDiffGrid.State = _gridState;
		RightDiffGrid.State = _gridState;
		_gridState.CellActivated += (_, e) => OpenPivotForRow(e.RowIndex, e.Pane);

		DataContextChanged += OnDataContextChanged;
		Opened += (_, _) =>
		{
			ScheduleRebuildGrid();
			LoadStartupFiles();
			StartBenchmarkIfRequested();
		};

		AddHandler(KeyDownEvent, OnWindowKeyDown, handledEventsToo: true);
		AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
		AddHandler(DragDrop.DropEvent, OnWindowDrop);
	}

	private void OnDataContextChanged(object? sender, EventArgs e)
	{
		if (_viewModel is not null)
		{
			_viewModel.DisplayColumns.CollectionChanged -= OnDisplayCollectionChanged;
			_viewModel.DisplayRows.CollectionChanged -= OnDisplayCollectionChanged;
			_viewModel.PropertyChanged -= OnViewModelPropertyChanged;
			_viewModel.SearchFocusRequested -= OnSearchFocusRequested;
		}

		_viewModel = DataContext as MainWindowViewModel;

		if (_viewModel is not null)
		{
			_viewModel.DisplayColumns.CollectionChanged += OnDisplayCollectionChanged;
			_viewModel.DisplayRows.CollectionChanged += OnDisplayCollectionChanged;
			_viewModel.PropertyChanged += OnViewModelPropertyChanged;
			_viewModel.SearchFocusRequested += OnSearchFocusRequested;
		}

		ScheduleRebuildGrid();
	}

	private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(MainWindowViewModel.IsPivotOpen) && _viewModel is not null && !_viewModel.IsPivotOpen)
		{
			RestorePivotReturnFocus();
		}
	}

	private void OnSearchFocusRequested(object? sender, EventArgs e)
	{
		// Posted at Background priority so this runs after the search row's IsVisible="{Binding
		// IsSearchMode}" binding has actually applied and laid out - focusing too early (same
		// frame) would target a control that isn't visible/focusable yet.
		Dispatcher.UIThread.Post(() =>
		{
			SearchTextBox.Focus();
			SearchTextBox.SelectAll();
		}, DispatcherPriority.Background);
	}

	private void OnDisplayCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		ScheduleRebuildGrid();
	}

	/// <summary>
	/// DisplayColumns and DisplayRows are replaced back to back; coalesce both notifications
	/// into one grid update once they're both done.
	/// </summary>
	private void ScheduleRebuildGrid()
	{
		if (_rebuildScheduled)
		{
			return;
		}

		_rebuildScheduled = true;
		Dispatcher.UIThread.Post(() =>
		{
			_rebuildScheduled = false;
			if (_viewModel is null)
			{
				return;
			}

			var newComparison = _viewModel.ComparisonVersion != _lastComparisonVersion;
			_lastComparisonVersion = _viewModel.ComparisonVersion;
			_gridState.SetData([.. _viewModel.DisplayRows], [.. _viewModel.DisplayColumns], newComparison);
		}, DispatcherPriority.Background);
	}

	private static Control CreateCellElement(DiffGridCellViewModel cell)
	{
		var visual = new DiffCellVisual(cell.DisplayValue, cell.IsOrphanPlaceholder, cell.IsOrphanRowData, cell.IsActualDifference);
		var textBlock = new TextBlock
		{
			Text = cell.DisplayValue,
			Foreground = DiffPalette.TextFor(visual)
		};

		Control content = cell.IsSearchMatch
			? new Border
			{
				BorderBrush = DiffPalette.SearchMatchBorder,
				BorderThickness = new Thickness(2),
				Padding = new Thickness(2),
				Child = textBlock
			}
			: textBlock;

		return new Border
		{
			Padding = new Thickness(4, 2),
			BorderBrush = DiffPalette.GridLine,
			BorderThickness = new Thickness(0, 0, 1, 1),
			Background = DiffPalette.BackgroundFor(visual) ?? Brushes.Transparent,
			Child = content
		};
	}

	private double GetBenchRowHeight() => _gridState.RowHeight;

	private double GetBenchColumnWidth(int column) => column < _gridState.Columns.Count ? _gridState.ColumnWidth(column) : double.NaN;

	private void BenchScrollBy(double dx, double dy)
	{
		var max = _gridState.MaxOffset;
		var x = _gridState.Offset.X + dx;
		var y = _gridState.Offset.Y + dy;
		_gridState.ScrollTo(new Vector(x > max.X ? 0 : x, y > max.Y ? 0 : y));
	}

	private void OnWindowKeyDown(object? sender, KeyEventArgs e)
	{
		if (_viewModel is null)
		{
			return;
		}

		if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
		{
			if (!_viewModel.IsColumnSettingsOpen && _viewModel.OpenSearchCommand.CanExecute(null))
			{
				_viewModel.OpenSearchCommand.Execute(null);
				e.Handled = true;
			}

			return;
		}

		if (_viewModel.IsColumnSettingsOpen)
		{
			if (e.Key == Key.Escape && _viewModel.ColumnSettingsCancelCommand.CanExecute(null))
			{
				_viewModel.ColumnSettingsCancelCommand.Execute(null);
				e.Handled = true;
			}

			return;
		}

		if (_viewModel.IsDelimitedTextConfigOpen)
		{
			if (e.Key == Key.Escape)
			{
				_viewModel.DelimitedTextConfigCancelCommand.Execute(null);
				e.Handled = true;
			}

			return;
		}

		if (!_viewModel.IsPivotOpen)
		{
			return;
		}

		switch (e.Key)
		{
			case Key.Escape:
				_viewModel.ClosePivotViewCommand.Execute(null);
				e.Handled = true;
				break;

			case Key.Up when _viewModel.PivotPreviousRowCommand.CanExecute(null):
				_viewModel.PivotPreviousRowCommand.Execute(null);
				e.Handled = true;
				break;

			case Key.Down when _viewModel.PivotNextRowCommand.CanExecute(null):
				_viewModel.PivotNextRowCommand.Execute(null);
				e.Handled = true;
				break;
		}
	}

	private void OnWindowDragOver(object? sender, DragEventArgs e)
	{
		e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
	}

	private void OnWindowDrop(object? sender, DragEventArgs e)
	{
		if (_viewModel is null)
		{
			return;
		}

		var files = e.DataTransfer.TryGetFiles();
		if (files is null || files.Length == 0)
		{
			return;
		}

		if (!TryGetLocalFilePaths(files, out var paths))
		{
			_viewModel.StatusText = "Drop 1 or 2 local files.";
			return;
		}

		var classifications = paths.Select(ClassifyDroppedFile).ToArray();

		if (classifications.Length == 2)
		{
			LoadBothSides(classifications, "Two files dropped");
			return;
		}

		var pane = DetermineDropZone(e) switch
		{
			DropZone.Left => _viewModel.LeftSource,
			DropZone.Right => _viewModel.RightSource,
			_ => null
		};

		if (pane is null)
		{
			_viewModel.StatusText = "Drop a single file onto the Left or Right grid, or drop two files anywhere to fill both.";
			return;
		}

		var classification = classifications[0];
		AssignSource(pane, classification);

		if (classification.NeedsWizard)
		{
			_viewModel.StatusText = $"Delimiter could not be detected for the dropped file — configure {pane.Title} before comparing.";
			_viewModel.ConfigureSource(pane);
			return;
		}

		TryTriggerLoad();
	}

	/// <summary>
	/// Files passed on the command line (<c>VisualDataDiff left.csv right.csv</c>) load exactly
	/// like two files dropped onto the window.
	/// </summary>
	public string[] StartupFiles { get; init; } = [];

	private void LoadStartupFiles()
	{
		if (_viewModel is null || StartupFiles.Length != 2)
		{
			return;
		}

		var paths = StartupFiles.Select(Path.GetFullPath).ToArray();
		if (!paths.All(File.Exists))
		{
			_viewModel.StatusText = "Command-line files not found: " + string.Join(", ", paths.Where(p => !File.Exists(p)));
			return;
		}

		LoadBothSides(paths.Select(ClassifyDroppedFile).ToArray(), "Two files given on the command line");
	}

	private void LoadBothSides(DroppedFileClassification[] classifications, string origin)
	{
		if (_viewModel is null)
		{
			return;
		}

		AssignSource(_viewModel.LeftSource, classifications[0]);
		AssignSource(_viewModel.RightSource, classifications[1]);

		var panes = new[] { _viewModel.LeftSource, _viewModel.RightSource };
		var wizardTargets = classifications
			.Zip(panes, (c, pane) => (c, pane))
			.Where(x => x.c.NeedsWizard)
			.Select(x => x.pane)
			.ToArray();

		if (wizardTargets.Length > 0)
		{
			_viewModel.StatusText = wizardTargets.Length == 2
				? $"{origin} — assigned to Left and Right. Delimiter could not be detected for either; configure Left, then configure Right."
				: $"{origin} — assigned to Left and Right. Delimiter could not be detected for {wizardTargets[0].Title}; configure it before comparing.";
			_viewModel.ConfigureSource(wizardTargets[0]);
			return;
		}

		_viewModel.StatusText = $"{origin} — assigned to Left and Right sources.";
		TryTriggerLoad();
	}

	private void TryTriggerLoad()
	{
		if (_viewModel is not null && _viewModel.ReloadCommand.CanExecute(null))
		{
			_viewModel.ReloadCommand.Execute(null);
		}
	}

	private readonly record struct DroppedFileClassification(
		string Path, SourceType SourceType, char Delimiter, char? QuoteCharacter, bool NeedsWizard);

	private static DroppedFileClassification ClassifyDroppedFile(string path)
	{
		var extension = Path.GetExtension(path);

		if (extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".xls", StringComparison.OrdinalIgnoreCase))
		{
			return new DroppedFileClassification(path, SourceType.Excel, ',', '"', NeedsWizard: false);
		}

		if (extension.Equals(".csv", StringComparison.OrdinalIgnoreCase))
		{
			return new DroppedFileClassification(path, SourceType.DelimitedText, ',', '"', NeedsWizard: false);
		}

		var sniff = DelimitedTextSniffer.TrySniff(path);
		if (sniff is { } result)
		{
			return new DroppedFileClassification(path, SourceType.DelimitedText, result.Delimiter, '"', NeedsWizard: false);
		}

		return new DroppedFileClassification(path, SourceType.DelimitedText, ',', '"', NeedsWizard: true);
	}

	private static void AssignSource(SourcePaneViewModel source, DroppedFileClassification classification)
	{
		source.SelectedSourceType = classification.SourceType;
		source.DelimiterCharacter = classification.Delimiter;
		source.QuoteCharacter = classification.QuoteCharacter;
		source.Location = classification.Path;
	}

	private static bool TryGetLocalFilePaths(IReadOnlyList<IStorageItem> files, out string[] paths)
	{
		paths = [];

		if (files.Count is < 1 or > 2)
		{
			return false;
		}

		var result = new string[files.Count];
		for (var i = 0; i < files.Count; i++)
		{
			var path = files[i].TryGetLocalPath();
			if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
			{
				return false;
			}

			result[i] = path;
		}

		paths = result;
		return true;
	}

	private DropZone DetermineDropZone(DragEventArgs e)
	{
		var visual = this.InputHitTest(e.GetPosition(this)) as Visual;
		if (visual is null)
		{
			return DropZone.None;
		}

		var ancestors = visual.GetSelfAndVisualAncestors().ToArray();

		if (ancestors.Contains(LeftSourceGroupBox))
		{
			return DropZone.Left;
		}

		if (ancestors.Contains(RightSourceGroupBox))
		{
			return DropZone.Right;
		}

		return DropZone.None;
	}

	private enum DropZone
	{
		None,
		Left,
		Right
	}

	private void OpenPivotForRow(int rowIndex, DiffGridPane pane)
	{
		if (_viewModel is null || rowIndex < 0 || rowIndex >= _viewModel.DisplayRows.Count)
		{
			return;
		}

		_pivotReturnPane = pane;
		_viewModel.OpenPivotView(_viewModel.DisplayRows[rowIndex]);
	}

	private void RestorePivotReturnFocus()
	{
		var pane = _pivotReturnPane;
		_pivotReturnPane = null;
		if (pane is null)
		{
			return;
		}

		// The active cell lives in the shared grid state, so it is still where the user left it.
		Dispatcher.UIThread.Post(() => pane.Focus(), DispatcherPriority.Background);
	}
}
