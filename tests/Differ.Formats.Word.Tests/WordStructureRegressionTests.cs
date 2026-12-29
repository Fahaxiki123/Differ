using Differ.Core.Abstractions;
using Differ.Core.Models;
using Differ.Core.Services;
using Differ.Formats.Binary;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace Differ.Formats.Word.Tests;

public sealed class WordStructureRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Differ.Tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedCellContentIsComparedAsync(bool contentControl)
    {
        OpenXmlElement Content(string text) => contentControl
            ? new SdtBlock(new SdtContentBlock(Paragraph(text)))
            : new Table(new TableRow(new TableCell(Paragraph(text))));
        var result = await CompareAsync(
            new Table(new TableRow(new TableCell(Paragraph("outer"), Content("old nested"), Paragraph("end")))),
            new Table(new TableRow(new TableCell(Paragraph("outer"), Content("new nested"), Paragraph("end")))));

        Assert.True(result.Summary.Changed > 0);
        Assert.Contains(result.Nodes, node => node.OldValue?.Contains("old nested", StringComparison.Ordinal) == true);
        Assert.Contains(result.Nodes, node => node.NewValue?.Contains("new nested", StringComparison.Ordinal) == true);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task UnknownCellBlockProducesWarningAsync()
    {
        var result = await CompareAsync(
            new Table(new TableRow(new TableCell(Paragraph("text")))),
            new Table(new TableRow(new TableCell(Paragraph("text"), new AltChunk { Id = "unsupported" }))));
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public async Task ReshapingTableIsStructuralWithFormattingDisabledAsync()
    {
        var result = await CompareAsync(
            new Table(Row("A", "B"), Row("C", "D")),
            new Table(Row("A", "B", "C", "D")));
        Assert.True(result.Summary.Changed > 0);
        Assert.Contains(result.Nodes, node => node.Kind == DiffKind.Modified);
    }

    [Fact]
    public async Task ChangingMergeSpanIsStructuralAsync()
    {
        var result = await CompareAsync(
            new Table(new TableRow(new TableCell(Paragraph("merged")))),
            new Table(new TableRow(new TableCell(new TableCellProperties(new GridSpan { Val = 2 }), Paragraph("merged")))));
        Assert.Equal(1, result.Summary.Modified);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InsertingTableRowLeavesFollowingRowsUnchangedAsync(bool compareFormatting)
    {
        var result = await CompareAsync(
            new Table(Row("A", "B"), Row("C", "D")),
            new Table(Row("new 1", "new 2"), Row("A", "B"), Row("C", "D")),
            new DiffOptions { CompareFormatting = compareFormatting });
        Assert.Equal(2, result.Summary.Added);
        Assert.Equal(0, result.Summary.Modified);
        Assert.Equal(0, result.Summary.Deleted);
        Assert.Equal(4, result.Nodes.Count(node => node.Kind == DiffKind.Unchanged));
    }

    [Fact]
    public async Task MovingOneLargeTableRowDoesNotChangeRemainingCellsAsync()
    {
        var rows = Enumerable.Range(0, 3_000).Select(index => $"行-{index}").ToArray();
        var result = await CompareAsync(
            new Table(rows.Select(value => Row(value))),
            new Table(rows.Prepend(rows[^1]).Take(rows.Length).Select(value => Row(value))));

        Assert.Equal(1, result.Summary.Added);
        Assert.Equal(1, result.Summary.Deleted);
        Assert.Equal(0, result.Summary.Modified);
        Assert.Equal(rows.Length - 1, result.Summary.Unchanged);
        var first = result.Nodes.First(node => node.Kind == DiffKind.Unchanged);
        Assert.Equal("1", first.Metadata["old.word.tableRow"]);
        Assert.Equal("2", first.Metadata["new.word.tableRow"]);
    }

    [Fact]
    public async Task SplittingTableKeepsContentOwnershipVisibleAsync()
    {
        var result = await CompareAsync(
            new Table(Row("A", "B"), Row("C", "D")),
            new SdtBlock(new SdtContentBlock(new Table(Row("A", "B")), new Table(Row("C", "D")))));
        Assert.True(result.Summary.Changed > 0);
    }

    [Fact]
    public async Task DeletedRowHasItsOwnAlignedDisplayKeyAsync()
    {
        var result = await CompareAsync(
            new Table(Row("removed A", "removed B"), Row("keep A", "keep B")),
            new Table(Row("keep A", "keep B")));
        var removed = result.Nodes.First(node => node.Kind == DiffKind.Deleted);
        var kept = result.Nodes.First(node => node.Kind == DiffKind.Unchanged);
        Assert.NotEqual(removed.Metadata["word.alignedTableRow"], kept.Metadata["word.alignedTableRow"]);
        Assert.Equal("2", kept.Metadata["old.word.tableRow"]);
        Assert.Equal("1", kept.Metadata["new.word.tableRow"]);
    }

    [Fact]
    public async Task RowAndCellContentControlsDoNotHideTableTextAsync()
    {
        var before = new Table(new SdtRow(new SdtContentRow(new TableRow(
            new SdtCell(new SdtContentCell(new TableCell(Paragraph("old text"))))))));
        var after = new Table(new SdtRow(new SdtContentRow(new TableRow(
            new SdtCell(new SdtContentCell(new TableCell(Paragraph("new text"))))))));
        var result = await CompareAsync(before, after);
        Assert.True(result.Summary.Changed > 0);
        Assert.Contains(result.Nodes, node => node.NewValue == "new text");
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task WhitespaceUsesSemanticDefaultWithStrictAndIgnoreAllOverridesAsync()
    {
        // Semantic default ignores layout-only spacing (extra spaces, CJK-adjacent spacing)
        // while preserving semantic word/number boundaries.
        Assert.Equal(0, (await CompareAsync(Paragraph("one two"), Paragraph("one  two"))).Summary.Changed);
        Assert.Equal(0, (await CompareAsync(Paragraph("城内 9 格守军"), Paragraph("城内9格守军"))).Summary.Changed);
        Assert.True((await CompareAsync(Paragraph("one two"), Paragraph("onetwo"))).Summary.Changed > 0);
        Assert.True((await CompareAsync(Paragraph("10 0"), Paragraph("100"))).Summary.Changed > 0);

        // StrictWordWhitespace enforces character-exact whitespace & soft-break checks.
        Assert.True((await CompareAsync(Paragraph("one two"), Paragraph("one  two"),
            new DiffOptions { StrictWordWhitespace = true })).Summary.Changed > 0);
        Assert.True((await CompareAsync(Paragraph("城内 9 格守军"), Paragraph("城内9格守军"),
            new DiffOptions { StrictWordWhitespace = true })).Summary.Changed > 0);

        // IgnoreWhitespace ignores all whitespace differences including word splits.
        Assert.Equal(0, (await CompareAsync(Paragraph("one two"), Paragraph("onetwo"),
            new DiffOptions { IgnoreWhitespace = true })).Summary.Changed);
    }

    [Fact]
    public async Task CrossToolHeadingStylesAndPlainParagraphsMatchWithoutUnresolvedGroupAsync()
    {
        Directory.CreateDirectory(_root);
        var oldPath = Path.Combine(_root, "heading-old.docx");
        var newPath = Path.Combine(_root, "heading-new.docx");

        CreateWithStyles(oldPath,
            styles:
            [
                new Style(new StyleName { Val = "heading 2" }, new StyleParagraphProperties(new OutlineLevel { Val = 1 }))
                {
                    Type = StyleValues.Paragraph,
                    StyleId = "Heading2"
                }
            ],
            blocks:
            [
                StyledParagraph("Heading2", "4. 概述"),
                Paragraph("城防本体属于主城基础建筑。"),
                StyledParagraph("Heading2", "5.1 参数表 (ParamData 新增项)")
            ]);

        CreateWithStyles(newPath,
            styles:
            [
                new Style(new StyleName { Val = "heading 2" }, new StyleParagraphProperties(new OutlineLevel { Val = 1 }))
                {
                    Type = StyleValues.Paragraph,
                    StyleId = "2"
                }
            ],
            blocks:
            [
                StyledParagraph("2", "4. 概述"),
                Paragraph("城防本体属于主城基础建筑。"),
                Paragraph("5.1 参数表 (ParamData 新增项)")
            ]);

        var result = await new WordDiffAdapter().CompareAsync(new DiffRequest
        {
            RelativePath = "C-城防系统.docx",
            BaseFilePath = oldPath,
            CurrentFilePath = newPath,
            Options = new DiffOptions { CompareFormatting = false }
        }, CancellationToken.None);

        Assert.Equal(0, result.Summary.Changed);
        Assert.Equal(3, result.Summary.Unchanged);
        Assert.DoesNotContain(result.Nodes, node => node.Metadata.ContainsKey("word.changeGroup"));
    }

    [Fact]
    public async Task BlankParagraphsAndPageOrColumnBreaksDoNotCreateFalseDiffsAsync()
    {
        Directory.CreateDirectory(_root);
        var oldPath = Path.Combine(_root, "layout-old.docx");
        var newPath = Path.Combine(_root, "layout-new.docx");

        CreateBlocks(oldPath,
            Paragraph("第一章 概述"),
            new Paragraph(new Run(new Text("城内 9 格守军与城外 9 格驻军") { Space = SpaceProcessingModeValues.Preserve })),
            Paragraph("第二章 配置表"));

        CreateBlocks(newPath,
            Paragraph("第一章 概述"),
            new Paragraph(new ParagraphProperties(new SpacingBetweenLines { After = "200" })),
            new Paragraph(new Run(new Text("  \u00A0\u200B ") { Space = SpaceProcessingModeValues.Preserve })),
            new Paragraph(
                new Run(new Text("城内9格守军") { Space = SpaceProcessingModeValues.Preserve }),
                new Run(new Break()),
                new Run(new Text("与城外9格驻军 ") { Space = SpaceProcessingModeValues.Preserve }),
                new Run(new Break { Type = BreakValues.Page }),
                new Run(new Break { Type = BreakValues.Column })),
            Paragraph("第二章 配置表"));

        var semantic = await new WordDiffAdapter().CompareAsync(new DiffRequest
        {
            RelativePath = "layout.docx",
            BaseFilePath = oldPath,
            CurrentFilePath = newPath
        }, CancellationToken.None);
        Assert.Equal(0, semantic.Summary.Changed);

        var strict = await new WordDiffAdapter().CompareAsync(new DiffRequest
        {
            RelativePath = "layout.docx",
            BaseFilePath = oldPath,
            CurrentFilePath = newPath,
            Options = new DiffOptions { StrictWordWhitespace = true }
        }, CancellationToken.None);
        Assert.True(strict.Summary.Changed > 0);
    }

    [Fact]
    public async Task RegeneratedNumberingIdIsIgnoredEvenWhenComparingFormattingAsync()
    {
        Directory.CreateDirectory(_root);
        var oldPath = Path.Combine(_root, "num-old.docx");
        var newPath = Path.Combine(_root, "num-new.docx");

        CreateBlocks(oldPath,
            new Paragraph(
                new ParagraphProperties(new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = 1 })),
                new Run(new Text("列表项一"))));
        CreateBlocks(newPath,
            new Paragraph(
                new ParagraphProperties(new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = 5 })),
                new Run(new Text("列表项一"))));

        var result = await new WordDiffAdapter().CompareAsync(new DiffRequest
        {
            RelativePath = "numbering.docx",
            BaseFilePath = oldPath,
            CurrentFilePath = newPath,
            Options = new DiffOptions { CompareFormatting = true }
        }, CancellationToken.None);

        Assert.Equal(0, result.Summary.Changed);
    }

    [Theory]
    [InlineData(".docx")]
    [InlineData(".doc")]
    public async Task DamagedWordFallsBackToActualByteComparisonAsync(string extension)
    {
        Directory.CreateDirectory(_root);
        var oldPath = Path.Combine(_root, "old" + extension);
        var newPath = Path.Combine(_root, "new" + extension);
        await File.WriteAllTextAsync(oldPath, "not a document - old");
        await File.WriteAllTextAsync(newPath, "not a document - new");
        var coordinator = new DiffCoordinator(new IFileDiffAdapter[]
            { new WordDiffAdapter(), new DocDiffAdapter(), new BinaryDiffAdapter() });
        var result = await coordinator.CompareAsync(new DiffRequest
        { RelativePath = "broken" + extension, BaseFilePath = oldPath, CurrentFilePath = newPath });
        Assert.Equal(FileKind.Binary, result.FileKind);
        Assert.True(result.Summary.Changed > 0);
        Assert.NotEmpty(result.Warnings);
    }

    private async Task<DiffDocument> CompareAsync(OpenXmlElement before, OpenXmlElement after, DiffOptions? options = null)
    {
        Directory.CreateDirectory(_root);
        var oldPath = Path.Combine(_root, "old.docx");
        var newPath = Path.Combine(_root, "new.docx");
        Create(oldPath, before);
        Create(newPath, after);
        return await new WordDiffAdapter().CompareAsync(new DiffRequest
        {
            RelativePath = "document.docx",
            BaseFilePath = oldPath,
            CurrentFilePath = newPath,
            Options = options ?? new DiffOptions()
        }, CancellationToken.None);
    }

    private static void Create(string path, OpenXmlElement block) => CreateBlocks(path, block);

    private static void CreateBlocks(string path, params OpenXmlElement[] blocks)
    {
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var mainPart = document.AddMainDocumentPart();
        var body = new Body();
        foreach (var block in blocks) body.Append(block);
        body.Append(new SectionProperties());
        mainPart.Document = new Document(body);
        mainPart.Document.Save();
    }

    private static void CreateWithStyles(string path, IEnumerable<Style> styles, IEnumerable<OpenXmlElement> blocks)
    {
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var mainPart = document.AddMainDocumentPart();
        var stylesPart = mainPart.AddNewPart<StyleDefinitionsPart>();
        var stylesRoot = new Styles();
        foreach (var style in styles) stylesRoot.Append(style);
        stylesPart.Styles = stylesRoot;
        stylesPart.Styles.Save();

        var body = new Body();
        foreach (var block in blocks) body.Append(block);
        body.Append(new SectionProperties());
        mainPart.Document = new Document(body);
        mainPart.Document.Save();
    }

    private static Paragraph StyledParagraph(string styleId, string text) => new(
        new ParagraphProperties(new ParagraphStyleId { Val = styleId }),
        new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve }));

    private static Paragraph Paragraph(string text) => new(new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
    private static TableRow Row(params string[] cells) => new(cells.Select(text => new TableCell(Paragraph(text))));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
