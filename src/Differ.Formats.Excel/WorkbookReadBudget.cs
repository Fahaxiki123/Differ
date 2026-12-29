using Differ.Core.Algorithms;
using Differ.Core.Security;
using Differ.Formats.Excel.Resources;

namespace Differ.Formats.Excel;

internal sealed record WorkbookReadLimits(
    long Cells = DiffPerformanceOptions.MaximumTabularCells,
    long SharedStrings = DiffPerformanceOptions.MaximumSharedStrings,
    long SharedCharacters = DiffPerformanceOptions.MaximumSharedStringCharacters);

// One instance per extracted workbook, never shared by both inputs or by
// concurrent requests on the same singleton adapter. The final aligned grid
// is checked separately because it also includes placeholders and blank cells.
internal sealed class WorkbookReadBudget(WorkbookReadLimits limits)
{
    private long _sharedStrings;
    private long _sharedCharacters;

    public long Cells { get; private set; }

    public void AddCell(int rows, int columns)
    {
        SpreadsheetGridBudget.Validate(rows, columns, ++Cells);
        if (Cells > limits.Cells)
        {
            throw new ComparisonResourceLimitException(ExcelStrings.AdapterGridLimit);
        }
    }

    public void AddSharedString()
    {
        if (++_sharedStrings > limits.SharedStrings)
        {
            throw new ComparisonResourceLimitException(ExcelStrings.AdapterSharedStringLimit);
        }
    }

    public void AddSharedCharacters(int count)
    {
        _sharedCharacters += count;
        if (_sharedCharacters > limits.SharedCharacters)
        {
            throw new ComparisonResourceLimitException(ExcelStrings.AdapterSharedStringLimit);
        }
    }
}
