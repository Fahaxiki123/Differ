using System.Globalization;
using Differ.Core.Algorithms;
using Differ.Core.Security;
using Differ.Formats.Excel.Resources;

namespace Differ.Formats.Excel;

internal static class SpreadsheetGridBudget
{
    public static void Validate(long rows, long columns, long cells)
    {
        if (rows > DiffPerformanceOptions.MaximumTabularRows
            || columns > DiffPerformanceOptions.MaximumTabularColumns
            || cells > DiffPerformanceOptions.MaximumTabularCells)
        {
            throw new ComparisonResourceLimitException(ExcelStrings.AdapterGridLimit);
        }
    }

    public static IReadOnlyList<ExcelRow> FillInternalRows(IReadOnlyList<ExcelRow> rows)
    {
        if (rows.Count == 0)
        {
            return rows;
        }

        var ordered = IsStrictlyAscending(rows) ? rows : rows.OrderBy(row => row.RowIndex).ToArray();
        var count = (long)ordered[^1].RowIndex - ordered[0].RowIndex + 1;
        Validate(count, 0, 0);
        if (count == ordered.Count)
        {
            return ordered;
        }

        var result = new List<ExcelRow>((int)count);
        uint next = ordered[0].RowIndex;
        foreach (var row in ordered)
        {
            while (next < row.RowIndex)
            {
                result.Add(new ExcelRow(next++, false, ExcelCellRow.Empty, string.Empty));
            }

            if (next != row.RowIndex)
            {
                throw new StructuralParseException(ExcelStrings.AdapterInvalidAddress);
            }

            result.Add(row);
            next++;
        }

        return result;
    }

    private static bool IsStrictlyAscending(IReadOnlyList<ExcelRow> rows)
    {
        for (var index = 1; index < rows.Count; index++)
        {
            if (rows[index].RowIndex <= rows[index - 1].RowIndex)
            {
                return false;
            }
        }

        return true;
    }

    public static int ColumnNumber(string column)
    {
        var result = 0;
        foreach (var value in column)
        {
            var letter = char.ToUpperInvariant(value);
            if (letter is < 'A' or > 'Z' || result > 16384)
            {
                throw new StructuralParseException(ExcelStrings.AdapterInvalidAddress);
            }

            result = (result * 26) + letter - 'A' + 1;
        }

        if (result is < 1 or > 16384)
        {
            throw new StructuralParseException(ExcelStrings.AdapterInvalidAddress);
        }

        return result;
    }

    public static (int Column, int Row) ParseAddress(string address)
    {
        var columnLength = 0;
        var columnNumber = 0;
        while (columnLength < address.Length && char.IsLetter(address[columnLength]))
        {
            var letter = char.ToUpperInvariant(address[columnLength]);
            if (letter is < 'A' or > 'Z' || columnNumber > 16384)
            {
                throw new StructuralParseException(ExcelStrings.AdapterInvalidAddress);
            }

            columnNumber = (columnNumber * 26) + letter - 'A' + 1;
            columnLength++;
        }

        if (columnLength == 0 || columnNumber is < 1 or > 16384
            || !int.TryParse(address.AsSpan(columnLength), NumberStyles.None,
                CultureInfo.InvariantCulture, out var row)
            || row is < 1 or > 1048576)
        {
            throw new StructuralParseException(ExcelStrings.AdapterInvalidAddress);
        }

        return (columnNumber, row);
    }
}
