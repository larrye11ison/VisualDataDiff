using VisualDataDiff.Models;

namespace VisualDataDiff.ViewModels;

/// <summary>
/// One row of the side-by-side grid. Deliberately holds no per-cell objects: the grid
/// reads cell values and states straight from <see cref="Row"/> while painting, so a
/// 200k x 40 comparison doesn't allocate millions of cell view models up front.
/// </summary>
public sealed class DiffGridRowViewModel
{
	public DiffGridRowViewModel(DiffRow row)
	{
		Row = row;
	}

	public DiffRow Row { get; }

	public bool HasDifferences => Row.HasDifferences;

	public bool IsOrphan => Row.IsLeftOrphan || Row.IsRightOrphan;

	public bool IsLeftOrphan => Row.IsLeftOrphan;

	public bool IsRightOrphan => Row.IsRightOrphan;
}
