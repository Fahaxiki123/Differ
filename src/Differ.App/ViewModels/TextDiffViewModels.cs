using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Differ.Core.Algorithms;
using Differ.Core.Models;

namespace Differ.App.ViewModels;

public sealed record TextDiffRowViewModel(
    string StableId,
    DiffKind Kind,
    int? OldIndex,
    int? NewIndex,
    string OldText,
    string NewText,
    IReadOnlyList<InlineDiffSegment> OldSegments,
    IReadOnlyList<InlineDiffSegment> NewSegments)
{
    private const string DefaultWordFontFamilyName = "Microsoft YaHei UI, Segoe UI";
    private static readonly FontFamily DefaultWordFontFamily = new(DefaultWordFontFamilyName);
    private static readonly ConcurrentDictionary<string, FontFamily> FontFamilyCache = new(StringComparer.Ordinal);
    private static readonly char[] HeadingSeparators = [' ', '\u3000'];
    private WordRowStyleCache? _styleCache;

    internal BinaryRowCache? BinaryCache { get; init; }
    internal int BinaryIndex { get; init; }

    public string OldText { get => BinaryCache?.Get(BinaryIndex).OldText ?? field; init; } = OldText;
    public string NewText { get => BinaryCache?.Get(BinaryIndex).NewText ?? field; init; } = NewText;
    public IReadOnlyList<InlineDiffSegment> OldSegments
    {
        get => BinaryCache?.Get(BinaryIndex).Inline.OldSegments ?? field;
        init;
    } = OldSegments;

    public IReadOnlyList<InlineDiffSegment> NewSegments
    {
        get => BinaryCache?.Get(BinaryIndex).Inline.NewSegments ?? field;
        init;
    } = NewSegments;

    public bool IsCollapsed { get; init; }

    public int HiddenCount { get; init; }

    public IRelayCommand? ExpandCommand { get; init; }

    public string CollapsedLabel => IsCollapsed ? OldText : string.Empty;

    public string Path { get; init; } = string.Empty;

    internal Lazy<InlineDiffResult>? InlineComparison { get; init; }

    public string InlineDiagnostic => InlineComparison?.Value.IsApproximate == true
        ? Differ.App.Resources.WordReviewStrings.ApproximateInline + Environment.NewLine + Differ.App.Resources.WordReviewStrings.SelectCharactersHint
        : Differ.App.Resources.WordReviewStrings.SelectCharactersHint;

    public string ChangeGroupKey => GetValue("word.changeGroup") ?? string.Empty;

    public bool IsSplitMergeGroup => GetValue("word.groupCorrespondence") == "split-merge";

    public int Depth { get; init; }

    public IReadOnlyDictionary<string, string> Metadata { get; init; } =
        System.Collections.ObjectModel.ReadOnlyDictionary<string, string>.Empty;

    public string KindLabel => DiffRowViewModel.Localize(Kind);

    public string OldLineNumberText => SpreadsheetRowViewModel.FormatRowNumber(OldIndex);

    public string NewLineNumberText => SpreadsheetRowViewModel.FormatRowNumber(NewIndex);

    public string ParagraphMarkerText => (NewIndex ?? OldIndex)?.ToString(
        CultureInfo.InvariantCulture) is { } index
        ? $"P{index}"
        : "P—";

    public bool HasDiffMarker => Kind != DiffKind.Unchanged;

    public bool IsHeading => GetStyleCache().IsHeading;

    public bool IsTableCell => !string.IsNullOrWhiteSpace(TableKey);

    public string TableKey => GetValue("word.alignedTableKey") ?? GetSideValue("word.tableKey")
        ?? string.Empty;

    public string TableRowKey => IsTableCell
        ? $"{TableKey}:{GetValue("word.alignedTableRow") ?? GetSideValue("word.tableRow") ?? string.Empty}"
        : string.Empty;

    public int TableColumnIndex => ParseInt(
        GetSideValue("word.tableColumn"),
        defaultValue: 1);

    public int TableColumnCount => Math.Max(
        TableColumnIndex,
        ParseInt(GetSideValue("word.tableColumnCount"), defaultValue: 1));

    public string BaseListMarker => GetStyleCache().BaseListMarker;

    public string MineListMarker => GetStyleCache().MineListMarker;

    public double BaseLeftInset => GetStyleCache().BaseLeftInset;

    public double MineLeftInset => GetStyleCache().MineLeftInset;

    public double BaseFirstLineInset => GetStyleCache().BaseFirstLineInset;

    public double MineFirstLineInset => GetStyleCache().MineFirstLineInset;

    public double BaseTextLeftInset => GetStyleCache().BaseTextLeftInset;
    public double MineTextLeftInset => GetStyleCache().MineTextLeftInset;
    public double BaseParagraphFirstLine => GetStyleCache().BaseParagraphFirstLine;
    public double MineParagraphFirstLine => GetStyleCache().MineParagraphFirstLine;
    public double BaseListMarkerInset => GetStyleCache().BaseListMarkerInset;
    public double MineListMarkerInset => GetStyleCache().MineListMarkerInset;

    public double BaseBeforeSpacing => GetTwips("old.word.beforeTwips");

    public double MineBeforeSpacing => GetTwips("new.word.beforeTwips");

    public double BaseAfterSpacing => GetTwips("old.word.afterTwips");

    public double MineAfterSpacing => GetTwips("new.word.afterTwips");

    public double BaseFontSize => GetStyleCache().BaseFontSize;

    public double MineFontSize => GetStyleCache().MineFontSize;

    public string BaseFontWeight => GetStyleCache().BaseIsBold ? "Bold" : "Normal";

    public string MineFontWeight => GetStyleCache().MineIsBold ? "Bold" : "Normal";

    public FontWeight BaseFontWeightValue => GetStyleCache().BaseIsBold ? FontWeights.Bold : FontWeights.Normal;

    public FontWeight MineFontWeightValue => GetStyleCache().MineIsBold ? FontWeights.Bold : FontWeights.Normal;

    public string BaseFontStyle => GetStyleCache().BaseIsItalic ? "Italic" : "Normal";

    public string MineFontStyle => GetStyleCache().MineIsItalic ? "Italic" : "Normal";

    public FontStyle BaseFontStyleValue => GetStyleCache().BaseIsItalic ? FontStyles.Italic : FontStyles.Normal;

    public FontStyle MineFontStyleValue => GetStyleCache().MineIsItalic ? FontStyles.Italic : FontStyles.Normal;

    public string BaseFontFamily => GetStyleCache().BaseFontFamilyName;

    public string MineFontFamily => GetStyleCache().MineFontFamilyName;

    public FontFamily BaseFontFamilyMedia => GetStyleCache().BaseFontFamilyMedia;

    public FontFamily MineFontFamilyMedia => GetStyleCache().MineFontFamilyMedia;

    public string BaseTextAlignment => GetStyleCache().BaseTextAlignmentName;

    public string MineTextAlignment => GetStyleCache().MineTextAlignmentName;

    public TextAlignment BaseTextAlignmentValue => GetStyleCache().BaseTextAlignmentValue;

    public TextAlignment MineTextAlignmentValue => GetStyleCache().MineTextAlignmentValue;

    public string BaseStyleId => GetValue("old.word.styleId") ?? string.Empty;

    public string MineStyleId => GetValue("new.word.styleId") ?? string.Empty;

    private WordRowStyleCache GetStyleCache()
    {
        var cached = _styleCache;
        if (cached is not null
            && ReferenceEquals(cached.Metadata, Metadata)
            && ReferenceEquals(cached.OldText, OldText)
            && ReferenceEquals(cached.NewText, NewText))
        {
            return cached;
        }

        cached = BuildStyleCache();
        _styleCache = cached;
        return cached;
    }

    private WordRowStyleCache BuildStyleCache()
    {
        var baseStyleId = GetValue("old.word.styleId") ?? string.Empty;
        var mineStyleId = GetValue("new.word.styleId") ?? string.Empty;
        var isHeading = baseStyleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase)
            || mineStyleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase)
            || IsHeadingText(OldText)
            || IsHeadingText(NewText);

        var baseListMarker = GetValue("old.word.listMarker") ?? string.Empty;
        var mineListMarker = GetValue("new.word.listMarker") ?? string.Empty;

        var baseLeft = ComputeIndent(GetTwips("old.word.leftTwips"), ParseInt(GetValue("old.word.listLevel"), 0));
        var mineLeft = ComputeIndent(GetTwips("new.word.leftTwips"), ParseInt(GetValue("new.word.listLevel"), 0));
        var baseFirstLine = ComputeFirstLineIndent(GetTwips("old.word.hangingTwips"), GetTwips("old.word.firstLineTwips"), baseLeft);
        var mineFirstLine = ComputeFirstLineIndent(GetTwips("new.word.hangingTwips"), GetTwips("new.word.firstLineTwips"), mineLeft);

        var baseFontFamilyName = GetValue("old.word.fontFamily") ?? DefaultWordFontFamilyName;
        var mineFontFamilyName = GetValue("new.word.fontFamily") ?? DefaultWordFontFamilyName;
        var baseAlignmentName = GetValue("old.word.alignment") ?? "Left";
        var mineAlignmentName = GetValue("new.word.alignment") ?? "Left";

        return new WordRowStyleCache(
            Metadata,
            OldText,
            NewText,
            isHeading,
            baseListMarker,
            mineListMarker,
            baseLeft,
            mineLeft,
            baseFirstLine,
            mineFirstLine,
            baseLeft + (baseListMarker.Length == 0 ? Math.Min(0, baseFirstLine) : 0),
            mineLeft + (mineListMarker.Length == 0 ? Math.Min(0, mineFirstLine) : 0),
            baseListMarker.Length == 0 ? baseFirstLine : 0,
            mineListMarker.Length == 0 ? mineFirstLine : 0,
            Math.Max(0, baseLeft + baseFirstLine),
            Math.Max(0, mineLeft + mineFirstLine),
            ComputeFontSize(GetValue("old.word.fontSizeHalfPoints")),
            ComputeFontSize(GetValue("new.word.fontSizeHalfPoints")),
            GetBool("old.word.bold"),
            GetBool("new.word.bold"),
            GetBool("old.word.italic"),
            GetBool("new.word.italic"),
            baseFontFamilyName,
            mineFontFamilyName,
            ResolveFontFamily(baseFontFamilyName),
            ResolveFontFamily(mineFontFamilyName),
            baseAlignmentName,
            mineAlignmentName,
            ParseAlignment(baseAlignmentName),
            ParseAlignment(mineAlignmentName));
    }

    private string? GetSideValue(string key)
    {
        return GetValue($"old.{key}") ?? GetValue($"new.{key}");
    }

    private string? GetValue(string key)
    {
        return Metadata.TryGetValue(key, out var value)
            && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;
    }

    private static double ComputeIndent(double left, int level)
    {
        // Left describes subsequent lines. Hanging is a negative first-line
        // offset, not an additional left margin on the entire paragraph.
        return Math.Clamp(left > 0 ? left : level * 18, 0, 120);
    }

    private static double ComputeFirstLineIndent(double hanging, double firstLine, double leftIndent)
    {
        return Math.Clamp(hanging > 0 ? -hanging : firstLine, -leftIndent, 96);
    }

    private double GetTwips(string key)
    {
        return ParseDouble(GetValue(key)) / 15d;
    }

    private static double ComputeFontSize(string? value)
    {
        var halfPoints = ParseDouble(value);
        return halfPoints > 0 ? halfPoints * (2d / 3d) : 13.5;
    }

    private static FontFamily ResolveFontFamily(string familyName)
    {
        if (string.Equals(familyName, DefaultWordFontFamilyName, StringComparison.Ordinal))
        {
            return DefaultWordFontFamily;
        }

        return FontFamilyCache.GetOrAdd(familyName, static name => new FontFamily(name));
    }

    private static TextAlignment ParseAlignment(string alignment) => alignment switch
    {
        "Center" => TextAlignment.Center,
        "Right" => TextAlignment.Right,
        "Justify" => TextAlignment.Justify,
        _ => TextAlignment.Left
    };

    private bool GetBool(string key)
    {
        return bool.TryParse(GetValue(key), out var value) && value;
    }

    private static int ParseInt(string? value, int defaultValue)
    {
        return int.TryParse(
            value,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var result)
            ? result
            : defaultValue;
    }

    private static double ParseDouble(string? value)
    {
        return double.TryParse(
            value,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var result)
            ? result
            : 0;
    }

    private static bool IsHeadingText(string value)
    {
        var text = value.AsSpan().Trim();
        if (text.Length == 0 || text.Length > 72)
        {
            return false;
        }

        if (text[0] == '第' && text.Contains('章'))
        {
            return true;
        }

        var firstSpace = text.IndexOfAny(HeadingSeparators);
        if (firstSpace <= 0 || firstSpace > 8 || !char.IsDigit(text[0]))
        {
            return false;
        }

        var dotCount = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '.' && ++dotCount > 2)
            {
                return false;
            }
        }

        return true;
    }

    private sealed record WordRowStyleCache(
        IReadOnlyDictionary<string, string> Metadata,
        string OldText,
        string NewText,
        bool IsHeading,
        string BaseListMarker,
        string MineListMarker,
        double BaseLeftInset,
        double MineLeftInset,
        double BaseFirstLineInset,
        double MineFirstLineInset,
        double BaseTextLeftInset,
        double MineTextLeftInset,
        double BaseParagraphFirstLine,
        double MineParagraphFirstLine,
        double BaseListMarkerInset,
        double MineListMarkerInset,
        double BaseFontSize,
        double MineFontSize,
        bool BaseIsBold,
        bool MineIsBold,
        bool BaseIsItalic,
        bool MineIsItalic,
        string BaseFontFamilyName,
        string MineFontFamilyName,
        FontFamily BaseFontFamilyMedia,
        FontFamily MineFontFamilyMedia,
        string BaseTextAlignmentName,
        string MineTextAlignmentName,
        TextAlignment BaseTextAlignmentValue,
        TextAlignment MineTextAlignmentValue);
}
