using System.Globalization;
using System.Text;
using System.Xml;
using Differ.Core.Abstractions;
using Differ.Core.Diagnostics;
using Differ.Core.Models;
using Differ.Core.Security;
using Differ.Formats.Excel.Resources;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace Differ.Formats.Excel;

/// <summary>
/// Open XML streaming extractor for .xlsx and the macro-enabled .xlsm container.
/// Uses XmlReader single-pass parsing for shared strings and worksheets to avoid
/// materializing full OpenXML DOM trees on large workbooks; VBA parts are never
/// loaded, so macros can neither run nor take part in the comparison.
/// </summary>
public sealed class ExcelDiffAdapter : IFileDiffAdapter
{
    private const long MaxPartCharacters = 64L * 1024 * 1024;
    private static readonly CompositeFormat SheetUnreadableFormat =
        CompositeFormat.Parse(ExcelStrings.AdapterSheetUnreadableFormat);
    private static readonly CompositeFormat SheetEmptyFormat =
        CompositeFormat.Parse(ExcelStrings.AdapterSheetEmptyFormat);

    private static readonly XmlReaderSettings SafeXmlSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxPartCharacters,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = false
    };

    internal WorkbookReadLimits ReadLimits { get; init; } = new();

    public FileKind FileKind => FileKind.Excel;

    public bool CanHandle(string path)
    {
        var extension = Path.GetExtension(path);
        return string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".xlsm", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<DiffDocument> CompareAsync(
        DiffRequest request,
        CancellationToken cancellationToken)
    {
        var oldTask = ExtractMeasuredAsync(request.BaseFilePath, request.Options.CompareFormatting, "excel.parse.base", cancellationToken);
        var newTask = ExtractMeasuredAsync(request.CurrentFilePath, request.Options.CompareFormatting, "excel.parse.mine", cancellationToken);
        await Task.WhenAll(oldTask, newTask).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        var comparison = SpreadsheetDiffEngine.Compare(
            oldTask.Result,
            newTask.Result,
            request.Options,
            cancellationToken,
            fileName: request.RelativePath);

        return new DiffDocument
        {
            RelativePath = request.RelativePath,
            FileKind = FileKind.Excel,
            BaseRevision = request.BaseRevision,
            Nodes = comparison.Nodes,
            Summary = DiffSummary.FromNodes(comparison.Nodes),
            Sections = comparison.Sections,
            TabularSections = comparison.TabularSections,
            Warnings = comparison.Warnings
        };
    }

    private async Task<ExcelLogicalWorkbook> ExtractMeasuredAsync(
        string? path,
        bool compareFormatting,
        string stageName,
        CancellationToken cancellationToken)
    {
        using var measurement = ComparisonMetrics.Measure(stageName, "Excel");
        return await ExtractAsync(path, compareFormatting, cancellationToken).ConfigureAwait(false);
    }

    private Task<ExcelLogicalWorkbook> ExtractAsync(
        string? path,
        bool compareFormatting,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path)
            || !File.Exists(path)
            || new FileInfo(path).Length == 0)
        {
            return Task.FromResult(new ExcelLogicalWorkbook([], [], HasFormulas: false));
        }

        return Task.Run(
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                OfficePackageGuard.Validate(path);

                using var document = SpreadsheetDocument.Open(
                    path,
                    isEditable: false,
                    new OpenSettings { AutoSave = false, MaxCharactersInPart = MaxPartCharacters });
                var workbookPart = document.WorkbookPart
                    ?? throw new InvalidDataException(ExcelStrings.AdapterWorkbookPartMissing);
                var workbook = workbookPart.Workbook
                    ?? throw new InvalidDataException(ExcelStrings.AdapterWorkbookEmpty);
                var budget = new WorkbookReadBudget(ReadLimits);
                var sharedStrings = ReadSharedStrings(workbookPart, budget, cancellationToken);
                var styles = compareFormatting ? new ExcelStyleResolver(workbookPart) : null;
                var sheets = new List<ExcelSheet>();
                var warnings = new List<string>();
                var hasFormulas = false;

                var sheetIndex = 0;
                foreach (var sheet in workbook.Sheets?.Elements<Sheet>()
                    ?? Enumerable.Empty<Sheet>())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    sheetIndex++;
                    if (sheet.Id?.Value is not { Length: > 0 } relationshipId
                        || workbookPart.GetPartById(relationshipId) is not WorksheetPart worksheetPart)
                    {
                        warnings.Add(string.Format(
                            CultureInfo.CurrentCulture,
                            SheetUnreadableFormat,
                            sheet.Name?.Value ?? sheetIndex.ToString(CultureInfo.InvariantCulture)));
                        continue;
                    }

                    var extracted = ExtractSheet(
                        sheet.Name?.Value ?? $"Sheet{sheetIndex}",
                        sheetIndex,
                        worksheetPart,
                        budget,
                        sharedStrings,
                        styles,
                        ref hasFormulas,
                        cancellationToken);
                    sheets.Add(extracted);
                }

                return new ExcelLogicalWorkbook(sheets, warnings, hasFormulas);
            },
            cancellationToken);
    }

    private static string[] ReadSharedStrings(WorkbookPart workbookPart, WorkbookReadBudget budget, CancellationToken cancellationToken)
    {
        var sharedPart = workbookPart.SharedStringTablePart;
        if (sharedPart is null)
        {
            return [];
        }

        var strings = new List<string>();
        using var stream = sharedPart.GetStream(FileMode.Open, FileAccess.Read);
        using var reader = XmlReader.Create(stream, SafeXmlSettings);
        var builder = new StringBuilder();
        var buffer = new char[4096];

        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            // Ignore the optional uniqueCount hint. Only actual entries
            // control list growth and the shared-string budget.
            if (reader.LocalName != "si")
            {
                continue;
            }

            if ((strings.Count & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            budget.AddSharedString();
            if (reader.IsEmptyElement)
            {
                strings.Add(string.Empty);
                continue;
            }

            builder.Clear();
            var siDepth = reader.Depth;
            var insidePhonetic = false;
            var phoneticDepth = -1;
            var hasNode = reader.Read();
            while (hasNode && reader.Depth > siDepth)
            {
                if (insidePhonetic)
                {
                    if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == phoneticDepth)
                    {
                        insidePhonetic = false;
                    }

                    hasNode = reader.Read();
                    continue;
                }

                if (reader.NodeType == XmlNodeType.Element)
                {
                    if (reader.LocalName == "rPh")
                    {
                        if (!reader.IsEmptyElement)
                        {
                            insidePhonetic = true;
                            phoneticDepth = reader.Depth;
                        }
                    }
                    else if (reader.LocalName == "t" && !reader.IsEmptyElement)
                    {
                        // Limit even a single rich-text run before allocating
                        // a complete string for it. Preserve spaces and CDATA.
                        while (reader.Read() && reader.NodeType != XmlNodeType.EndElement)
                        {
                            if (reader.NodeType == XmlNodeType.Element)
                            {
                                throw new StructuralParseException(ExcelStrings.AdapterSharedStringInvalid);
                            }

                            if (!reader.HasValue) continue;
                            int count;
                            while ((count = reader.ReadValueChunk(buffer, 0, buffer.Length)) > 0)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                budget.AddSharedCharacters(count);
                                builder.Append(buffer, 0, count);
                            }
                        }
                        hasNode = reader.Read();
                        continue;
                    }
                }

                hasNode = reader.Read();
            }

            strings.Add(builder.ToString());
        }

        return strings.ToArray();
    }

    private readonly record struct DeferredSharedFormula(
        int RowListIndex,
        int ColumnNumber,
        int RowNumber,
        uint SharedIndex);

    private static ExcelSheet ExtractSheet(
        string name,
        int index,
        WorksheetPart worksheetPart,
        WorkbookReadBudget budget,
        string[] sharedStrings,
        ExcelStyleResolver? styles,
        ref bool hasFormulas,
        CancellationToken cancellationToken)
    {
        var comments = ReadComments(worksheetPart);
        var hasComments = comments.Count > 0;
        var defaultStyleSignature = styles?.Resolve(null);
        var formulas = new SharedFormulaResolver();
        var pendingSharedFormulas = new List<DeferredSharedFormula>();
        var rows = new List<ExcelRow>();
        var mergedRanges = new List<string>();
        var hiddenColumns = new List<string>();
        var rowCellsBuffer = new List<ExcelCell>(64);
        var textBuilder = new StringBuilder();
        var seenWorksheetRoot = false;
        var rowsStrictlyAscending = true;
        var lastRowIndex = 0U;

        using (var stream = worksheetPart.GetStream(FileMode.Open, FileAccess.Read))
        using (var reader = XmlReader.Create(stream, SafeXmlSettings))
        {
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (!seenWorksheetRoot)
                {
                    seenWorksheetRoot = reader.LocalName == "worksheet";
                    if (!seenWorksheetRoot)
                    {
                        throw new InvalidDataException(string.Format(
                            CultureInfo.CurrentCulture,
                            SheetEmptyFormat,
                            name));
                    }

                    continue;
                }

                switch (reader.LocalName)
                {
                    case "cols":
                        ReadHiddenColumns(reader, hiddenColumns);
                        break;

                    case "sheetData":
                        if (!reader.IsEmptyElement)
                        {
                            ReadSheetData(
                                reader,
                                rows,
                                rowCellsBuffer,
                                textBuilder,
                                sharedStrings,
                                styles,
                                defaultStyleSignature,
                                comments,
                                hasComments,
                                formulas,
                                pendingSharedFormulas,
                                budget,
                                ref hasFormulas,
                                ref rowsStrictlyAscending,
                                ref lastRowIndex,
                                cancellationToken);
                        }
                        break;

                    case "mergeCells":
                        ReadMergedCells(reader, mergedRanges);
                        break;
                }
            }
        }

        if (!seenWorksheetRoot)
        {
            throw new InvalidDataException(string.Format(
                CultureInfo.CurrentCulture,
                SheetEmptyFormat,
                name));
        }

        if (pendingSharedFormulas.Count > 0)
        {
            foreach (var pending in pendingSharedFormulas)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var resolved = formulas.ResolveSharedOrThrow(
                    pending.SharedIndex, pending.ColumnNumber, pending.RowNumber);
                var existingRow = rows[pending.RowListIndex];
                if (existingRow.Cells.TryGetCell(pending.ColumnNumber, out var existingCell))
                {
                    var updatedCells = existingRow.Cells.WithCell(existingCell with { Formula = resolved });
                    var updatedSignature = pending.RowListIndex < 100
                        ? SpreadsheetDiffEngine.BuildRowSignature(updatedCells)
                        : string.Empty;
                    rows[pending.RowListIndex] = existingRow with { Cells = updatedCells, Signature = updatedSignature };
                }
            }
        }

        if (!rowsStrictlyAscending || hasComments)
        {
            var rowsByIndex = new Dictionary<uint, ExcelRow>(rows.Count);
            foreach (var row in rows)
            {
                if (!rowsByIndex.TryAdd(row.RowIndex, row))
                {
                    throw new StructuralParseException(ExcelStrings.AdapterInvalidAddress);
                }
            }

            // Comments are stored in a separate part and can address an otherwise
            // omitted blank cell. They must survive the sparse sheet extraction.
            foreach (var (address, comment) in comments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var position = SpreadsheetGridBudget.ParseAddress(address);
                rowsByIndex.TryGetValue((uint)position.Row, out var row);
                if (row?.Cells.ContainsColumn(position.Column) == true)
                {
                    continue;
                }

                budget.AddCell(rowsByIndex.Count + (row is null ? 1 : 0), (row?.Cells.Count ?? 0) + 1);
                var blankCell = new ExcelCell(
                    position.Row,
                    position.Column,
                    string.Empty,
                    null,
                    "blank",
                    comment,
                    defaultStyleSignature,
                    DefaultStyleSignature: defaultStyleSignature);
                var updatedCells = (row?.Cells ?? ExcelCellRow.Empty).WithCell(blankCell);
                rowsByIndex[(uint)position.Row] = new ExcelRow(
                    (uint)position.Row,
                    row?.Hidden ?? false,
                    updatedCells,
                    position.Row <= 100 ? SpreadsheetDiffEngine.BuildRowSignature(updatedCells) : string.Empty);
            }

            rows = rowsByIndex.Values.OrderBy(row => row.RowIndex).ToList();
        }

        return new ExcelSheet(
            name,
            index,
            SpreadsheetGridBudget.FillInternalRows(rows),
            mergedRanges,
            hiddenColumns,
            SpreadsheetDiffEngine.BuildSheetSignature(rows));
    }

    private static void ReadHiddenColumns(XmlReader reader, List<string> hiddenColumns)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        var depth = reader.Depth;
        while (reader.Read() && reader.Depth > depth)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "col")
            {
                if (ParseXmlBool(reader.GetAttribute("hidden")))
                {
                    var min = reader.GetAttribute("min") ?? "0";
                    var max = reader.GetAttribute("max") ?? "0";
                    hiddenColumns.Add($"{min}:{max}");
                }
            }
        }
    }

    private static void ReadMergedCells(XmlReader reader, List<string> mergedRanges)
    {
        if (reader.IsEmptyElement)
        {
            return;
        }

        var depth = reader.Depth;
        while (reader.Read() && reader.Depth > depth)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "mergeCell")
            {
                var reference = reader.GetAttribute("ref");
                if (!string.IsNullOrWhiteSpace(reference))
                {
                    mergedRanges.Add(reference);
                }
            }
        }
    }

    private static void ReadSheetData(
        XmlReader reader,
        List<ExcelRow> rows,
        List<ExcelCell> rowCellsBuffer,
        StringBuilder textBuilder,
        string[] sharedStrings,
        ExcelStyleResolver? styles,
        string? defaultStyleSignature,
        Dictionary<string, string> comments,
        bool hasComments,
        SharedFormulaResolver formulas,
        List<DeferredSharedFormula> pendingSharedFormulas,
        WorkbookReadBudget budget,
        ref bool hasFormulas,
        ref bool rowsStrictlyAscending,
        ref uint lastRowIndex,
        CancellationToken cancellationToken)
    {
        var sheetDataDepth = reader.Depth;
        while (reader.Read() && reader.Depth > sheetDataDepth)
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "row")
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            SpreadsheetGridBudget.Validate(rows.Count + 1, 0, budget.Cells);
            var rowAttr = reader.GetAttribute("r");
            var hasExplicitRowIndex = uint.TryParse(rowAttr, NumberStyles.None,
                CultureInfo.InvariantCulture, out var rowIndex);
            var hidden = ParseXmlBool(reader.GetAttribute("hidden"));

            rowCellsBuffer.Clear();
            var nextColumn = 0;

            if (!reader.IsEmptyElement)
            {
                var rowDepth = reader.Depth;
                while (reader.Read() && reader.Depth > rowDepth)
                {
                    if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "c")
                    {
                        continue;
                    }

                    if ((budget.Cells & 255) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    budget.AddCell(rows.Count + 1, rowCellsBuffer.Count + 1);

                    var cellRef = reader.GetAttribute("r");
                    var dataTypeToken = reader.GetAttribute("t");
                    var styleAttr = reader.GetAttribute("s");
                    uint? styleIndex = uint.TryParse(styleAttr, NumberStyles.None,
                        CultureInfo.InvariantCulture, out var parsedStyle)
                        ? parsedStyle
                        : null;

                    int cellColumn;
                    int cellRow;
                    if (cellRef is { Length: > 0 })
                    {
                        var position = SpreadsheetGridBudget.ParseAddress(cellRef);
                        if (!hasExplicitRowIndex)
                        {
                            rowIndex = (uint)position.Row;
                            hasExplicitRowIndex = true;
                        }

                        if (position.Row != rowIndex || position.Column <= nextColumn)
                        {
                            throw new StructuralParseException(ExcelStrings.AdapterInvalidAddress);
                        }

                        cellColumn = position.Column;
                        cellRow = position.Row;
                    }
                    else
                    {
                        if (!hasExplicitRowIndex)
                        {
                            rowIndex = rows.Count == 0 ? 1U : rows[^1].RowIndex + 1;
                            hasExplicitRowIndex = true;
                        }

                        cellColumn = nextColumn + 1;
                        cellRow = checked((int)rowIndex);
                    }

                    nextColumn = cellColumn;

                    string rawValue = string.Empty;
                    string? inlineString = null;
                    string? formulaText = null;
                    var hasFormulaElement = false;
                    var isSharedFormula = false;
                    uint? sharedIndex = null;
                    string? sharedRef = null;

                    if (!reader.IsEmptyElement)
                    {
                        var cellDepth = reader.Depth;
                        var hasCellNode = reader.Read();
                        while (hasCellNode && reader.Depth > cellDepth)
                        {
                            if (reader.NodeType != XmlNodeType.Element)
                            {
                                hasCellNode = reader.Read();
                                continue;
                            }

                            switch (reader.LocalName)
                            {
                                case "v":
                                    if (reader.IsEmptyElement)
                                    {
                                        rawValue = string.Empty;
                                        hasCellNode = reader.Read();
                                    }
                                    else
                                    {
                                        rawValue = reader.ReadElementContentAsString();
                                        hasCellNode = !reader.EOF;
                                    }
                                    break;

                                case "f":
                                    hasFormulaElement = true;
                                    var formulaType = reader.GetAttribute("t");
                                    isSharedFormula = string.Equals(formulaType, "shared", StringComparison.Ordinal);
                                    if (uint.TryParse(reader.GetAttribute("si"), NumberStyles.None,
                                            CultureInfo.InvariantCulture, out var parsedSi))
                                    {
                                        sharedIndex = parsedSi;
                                    }

                                    sharedRef = reader.GetAttribute("ref");
                                    if (reader.IsEmptyElement)
                                    {
                                        formulaText = string.Empty;
                                        hasCellNode = reader.Read();
                                    }
                                    else
                                    {
                                        formulaText = reader.ReadElementContentAsString();
                                        hasCellNode = !reader.EOF;
                                    }
                                    break;

                                case "is":
                                    inlineString = ReadInlineString(reader, textBuilder);
                                    hasCellNode = reader.Read();
                                    break;

                                default:
                                    hasCellNode = reader.Read();
                                    break;
                            }
                        }
                    }

                    string? resolvedFormula = null;
                    if (hasFormulaElement)
                    {
                        hasFormulas = true;
                        if (isSharedFormula)
                        {
                            if (sharedIndex is not { } si)
                            {
                                throw SharedFormulaResolver.CreateInvalidFormulaException();
                            }

                            if (!string.IsNullOrEmpty(formulaText))
                            {
                                var masterAddress = cellRef ?? $"{SpreadsheetDiffEngine.GetColumnLetter(cellColumn - 1)}{cellRow}";
                                formulas.RegisterMaster(si, masterAddress, formulaText, sharedRef);
                                resolvedFormula = formulas.ResolveSharedOrThrow(si, cellColumn, cellRow);
                            }
                            else if (formulas.TryResolveShared(si, cellColumn, cellRow, out var expanded))
                            {
                                resolvedFormula = expanded;
                            }
                            else
                            {
                                pendingSharedFormulas.Add(new DeferredSharedFormula(rows.Count, cellColumn, cellRow, si));
                                resolvedFormula = string.Empty;
                            }
                        }
                        else
                        {
                            if (string.IsNullOrEmpty(formulaText))
                            {
                                throw SharedFormulaResolver.CreateInvalidFormulaException();
                            }

                            resolvedFormula = formulaText;
                        }
                    }

                    var displayValue = ResolveValue(dataTypeToken, rawValue, inlineString, sharedStrings);
                    var semanticType = GetSemanticType(dataTypeToken, rawValue, hasFormulaElement);
                    string? comment = null;
                    if (hasComments)
                    {
                        var lookupAddress = cellRef ?? $"{SpreadsheetDiffEngine.GetColumnLetter(cellColumn - 1)}{cellRow}";
                        comments.TryGetValue(lookupAddress, out comment);
                    }

                    rowCellsBuffer.Add(new ExcelCell(
                        cellRow,
                        cellColumn,
                        displayValue,
                        resolvedFormula,
                        semanticType,
                        comment,
                        styles?.Resolve(styleIndex),
                        DefaultStyleSignature: defaultStyleSignature));
                }
            }

            if (!hasExplicitRowIndex)
            {
                rowIndex = rows.Count == 0 ? 1U : rows[^1].RowIndex + 1;
            }

            if (rows.Count > 0 && rowIndex <= lastRowIndex)
            {
                rowsStrictlyAscending = false;
            }

            lastRowIndex = rowIndex;
            var cellRowCollection = ExcelCellRow.FromSorted(rowCellsBuffer);
            rows.Add(new ExcelRow(
                rowIndex,
                hidden,
                cellRowCollection,
                rows.Count < 100 ? SpreadsheetDiffEngine.BuildRowSignature(cellRowCollection) : string.Empty));
        }
    }

    private static string ReadInlineString(XmlReader reader, StringBuilder builder)
    {
        if (reader.IsEmptyElement)
        {
            return string.Empty;
        }

        builder.Clear();
        var depth = reader.Depth;
        var insidePhonetic = false;
        var phoneticDepth = -1;
        var hasNode = reader.Read();
        while (hasNode && reader.Depth > depth)
        {
            if (insidePhonetic)
            {
                if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == phoneticDepth)
                {
                    insidePhonetic = false;
                }

                hasNode = reader.Read();
                continue;
            }

            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.LocalName == "rPh")
                {
                    if (!reader.IsEmptyElement)
                    {
                        insidePhonetic = true;
                        phoneticDepth = reader.Depth;
                    }
                }
                else if (reader.LocalName == "t" && !reader.IsEmptyElement)
                {
                    builder.Append(reader.ReadElementContentAsString());
                    hasNode = !reader.EOF;
                    continue;
                }
            }

            hasNode = reader.Read();
        }

        return builder.ToString();
    }

    private static bool ParseXmlBool(string? value) =>
        value is "1" or "true" or "TRUE" or "True";

    private static Dictionary<string, string> ReadComments(
        WorksheetPart worksheetPart)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var commentPart = worksheetPart.WorksheetCommentsPart;
        if (commentPart?.Comments?.CommentList is null)
        {
            return result;
        }

        foreach (var comment in commentPart.Comments.CommentList.Elements<Comment>())
        {
            if (comment.Reference?.Value is { Length: > 0 } reference)
            {
                result[reference] = comment.CommentText?.InnerText ?? string.Empty;
            }
        }

        return result;
    }

    private static string GetSemanticType(string? dataTypeToken, string rawValue, bool hasFormula)
    {
        var token = string.IsNullOrEmpty(dataTypeToken) ? "n" : dataTypeToken;
        return token is "s" or "str" or "inlineStr" ? "s"
            : token == "n" && rawValue.Length == 0 && !hasFormula ? "blank"
            : token;
    }

    private static string ResolveValue(
        string? dataTypeToken,
        string rawValue,
        string? inlineString,
        string[] sharedStrings)
    {
        if (dataTypeToken is "s")
        {
            if (int.TryParse(rawValue, NumberStyles.None, CultureInfo.InvariantCulture, out var sharedStringIndex)
                && (uint)sharedStringIndex < (uint)sharedStrings.Length)
            {
                return sharedStrings[sharedStringIndex];
            }

            throw new StructuralParseException(ExcelStrings.AdapterSharedStringInvalid);
        }

        if (dataTypeToken is "inlineStr")
        {
            return inlineString ?? string.Empty;
        }

        if (dataTypeToken is "b")
        {
            return rawValue == "1" ? "TRUE" : "FALSE";
        }

        if (dataTypeToken is null or "" or "n")
        {
            if (rawValue.Length == 0 || IsCanonicalInteger(rawValue))
            {
                return rawValue;
            }

            if (double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric))
            {
                return numeric.ToString("R", CultureInfo.InvariantCulture);
            }
        }

        return rawValue;
    }

    private static bool IsCanonicalInteger(string value)
    {
        if (value.Length == 0 || value.Length > 15)
        {
            return false;
        }

        var start = value[0] == '-' ? 1 : 0;
        if (start == value.Length)
        {
            return false;
        }

        if (value[start] == '0')
        {
            return value.Length == 1;
        }

        for (var index = start; index < value.Length; index++)
        {
            if (!char.IsAsciiDigit(value[index]))
            {
                return false;
            }
        }

        return true;
    }
}
