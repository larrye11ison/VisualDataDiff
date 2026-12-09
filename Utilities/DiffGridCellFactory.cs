using VisualDataDiff.Models;
using VisualDataDiff.ViewModels;

namespace VisualDataDiff.Utilities;

/// <summary>
/// How one side of one cell should look. Allocation-free, so the main grid can compute it
/// for every visible cell on every frame.
/// </summary>
public readonly record struct DiffCellVisual(
	string Value,
	bool IsOrphanPlaceholder,
	bool IsOrphanRowData,
	bool IsActualDifference);

/// <summary>
/// Single place that decides how a <see cref="DiffCell"/> maps to the left/right
/// appearance shown in any grid (side-by-side or pivoted).
/// Keep all "is this cell different / missing" logic here so every view stays consistent.
/// </summary>
public static class DiffGridCellFactory
{
	public static DiffCellVisual GetVisual(DiffRow row, DiffCell cell, bool isLeft)
	{
		var hasOrphan = row.IsLeftOrphan || row.IsRightOrphan;
		return new DiffCellVisual(
			Value: (isLeft ? cell.LeftValue : cell.RightValue) ?? string.Empty,
			IsOrphanPlaceholder: isLeft ? row.IsRightOrphan : row.IsLeftOrphan,
			IsOrphanRowData: isLeft ? row.IsLeftOrphan : row.IsRightOrphan,
			IsActualDifference: cell.IsDifferent && !hasOrphan);
	}

	public static DiffGridCellViewModel CreateLeft(DiffRow row, DiffCell cell, bool isSearchMatch = false)
		=> Create(row, cell, isLeft: true, isSearchMatch);

	public static DiffGridCellViewModel CreateRight(DiffRow row, DiffCell cell, bool isSearchMatch = false)
		=> Create(row, cell, isLeft: false, isSearchMatch);

	private static DiffGridCellViewModel Create(DiffRow row, DiffCell cell, bool isLeft, bool isSearchMatch)
	{
		var visual = GetVisual(row, cell, isLeft);
		return new DiffGridCellViewModel
		{
			Value = visual.Value,
			IsDifferent = cell.IsDifferent,
			IsOrphanPlaceholder = visual.IsOrphanPlaceholder,
			IsOrphanRowData = visual.IsOrphanRowData,
			IsActualDifference = visual.IsActualDifference,
			IsSearchMatch = isSearchMatch
		};
	}
}
