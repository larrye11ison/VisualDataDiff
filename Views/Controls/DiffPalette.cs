using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using VisualDataDiff.Utilities;

namespace VisualDataDiff.Views.Controls;

/// <summary>
/// The one set of colors used for diff cells everywhere (side-by-side grid and pivot view).
/// </summary>
public static class DiffPalette
{
	public static readonly IBrush ActualDifferenceBackground = new ImmutableSolidColorBrush(Color.Parse("#2B7F3F00"));
	public static readonly IBrush OrphanRowBackground = new ImmutableSolidColorBrush(Color.Parse("#404682B4"));
	public static readonly IBrush OrphanPlaceholder = CreateHatchBrush();
	public static readonly IBrush GridLine = new ImmutableSolidColorBrush(Color.Parse("#33FFFFFF"));
	public static readonly IBrush SearchMatchBorder = new ImmutableSolidColorBrush(Color.Parse("#FF2ECC71"));
	public static readonly IBrush ActiveCellBorder = new ImmutableSolidColorBrush(Color.Parse("#FF3E9BFF"));

	public static readonly IBrush NormalText = Brushes.White;
	public static readonly IBrush DifferenceText = Brushes.Goldenrod;
	public static readonly IBrush OrphanText = Brushes.DodgerBlue;

	public static IBrush TextFor(in DiffCellVisual cell)
		=> cell.IsActualDifference ? DifferenceText
			: cell.IsOrphanRowData ? OrphanText
			: NormalText;

	public static IBrush? BackgroundFor(in DiffCellVisual cell)
		=> cell.IsOrphanPlaceholder ? OrphanPlaceholder
			: cell.IsOrphanRowData ? OrphanRowBackground
			: cell.IsActualDifference ? ActualDifferenceBackground
			: null;

	private static IBrush CreateHatchBrush()
	{
		return new LinearGradientBrush
		{
			StartPoint = new RelativePoint(0, 0, RelativeUnit.Absolute),
			EndPoint = new RelativePoint(10, 10, RelativeUnit.Absolute),
			SpreadMethod = GradientSpreadMethod.Repeat,
			GradientStops =
			[
				new GradientStop(Colors.Transparent, 0.00),
				new GradientStop(Colors.Transparent, 0.34),
				new GradientStop(Color.Parse("#606060"), 0.34),
				new GradientStop(Color.Parse("#606060"), 0.40),
				new GradientStop(Colors.Transparent, 0.40),
				new GradientStop(Colors.Transparent, 1.00)
			]
		}.ToImmutable();
	}
}
