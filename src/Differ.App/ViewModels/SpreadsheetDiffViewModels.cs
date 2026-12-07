using System.Buffers;
using System.Collections;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using Differ.Core.Algorithms;
using Differ.Core.Models;

namespace Differ.App.ViewModels;

public sealed record SpreadsheetColumnViewModel(
    string Key,
    double Width,
    bool HasDifferences)
{
    public string? BaseColumn { get; init; }
    public string? MineColumn { get; init; }
    public string? FieldName { get; init; }
    public string? DisplayHeader { get; init; }
    public string? MappingToolTip { get; init; }
    public string HeaderText => DisplayHeader ?? Key;
}

public sealed record SpreadsheetCellViewModel
{
    private readonly string? _rawDetails;
    private string? _toolTipText;
    private IReadOnlyList<InlineDiffSegment>? _segments;
    private IReadOnlyList<InlineDiffSegment>? _detailsSegments;

    public SpreadsheetCellViewModel(
        string address,
        string text,
        string detailsText,
        string toolTipText,
        DiffKind kind,
        IReadOnlyList<InlineDiffSegment> segments,
        IReadOnlyList<InlineDiffSegment> detailsSegments)
    {
        Address = address;
        Text = text;
        DetailsText = detailsText;
        _toolTipText = toolTipText;
        Kind = kind;
        _segments = segments;
        _detailsSegments = detailsSegments;
    }

    internal SpreadsheetCellViewModel(
        string address,
        string text,
        string? rawDetails,
        DiffKind kind)
    {
        Address = address;
        Text = text;
        _rawDetails = rawDetails;
        DetailsText = string.IsNullOrWhiteSpace(rawDetails) ? text : rawDetails;
        Kind = kind;
    }

    public string Address { get; init; }

    public string Text { get; init; }

    public string DetailsText { get; init; }

    public string ToolTipText
    {
        get => _toolTipText ??= ComparisonPresentationBuilder.BuildCellToolTip(Address, Text, _rawDetails);
        init => _toolTipText = value;
    }

    public DiffKind Kind { get; init; }

    public IReadOnlyList<InlineDiffSegment> Segments
    {
        get => _segments ??= BuildUnchangedSegments(Text);
        init => _segments = value;
    }

    public IReadOnlyList<InlineDiffSegment> DetailsSegments
    {
        get => _detailsSegments ??= string.Equals(DetailsText, Text, StringComparison.Ordinal)
            ? Segments
            : BuildUnchangedSegments(DetailsText);
        init => _detailsSegments = value;
    }

    public bool HasDifference => Kind != DiffKind.Unchanged;

    public bool IsContentReplacement { get; init; }

    public bool Equals(SpreadsheetCellViewModel? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return Kind == other.Kind
            && IsContentReplacement == other.IsContentReplacement
            && string.Equals(Address, other.Address, StringComparison.Ordinal)
            && string.Equals(Text, other.Text, StringComparison.Ordinal)
            && string.Equals(DetailsText, other.DetailsText, StringComparison.Ordinal)
            && string.Equals(ToolTipText, other.ToolTipText, StringComparison.Ordinal)
            && Equals(Segments, other.Segments)
            && Equals(DetailsSegments, other.DetailsSegments);
    }

    public override int GetHashCode() => HashCode.Combine(
        Address,
        Text,
        DetailsText,
        ToolTipText,
        Kind,
        Segments,
        DetailsSegments,
        IsContentReplacement);

    internal static DiffKind GetEmphasisKind(DiffKind kind, bool isContentReplacement, bool isBaseSide) => kind switch
    {
        DiffKind.Modified when isContentReplacement => isBaseSide ? DiffKind.Deleted : DiffKind.Added,
        DiffKind.Added when isBaseSide => DiffKind.Unchanged,
        DiffKind.Deleted when !isBaseSide => DiffKind.Unchanged,
        _ => kind
    };

    private static InlineDiffSegment[] BuildUnchangedSegments(string text) =>
        string.IsNullOrEmpty(text)
            ? []
            : [new InlineDiffSegment(text, false)];
}

/// <summary>
/// Lazy cell view-model pair backed by a <see cref="CompactTabularCellList"/>.
/// Avoids allocating cell view-models, inline segments, addresses and tooltips
/// for off-screen rows while preserving shared-reference guarantees on demand.
/// </summary>
internal sealed class DeferredSpreadsheetCellPair
{
    private readonly CompactTabularCellList _compact;
    private SpreadsheetCellViewModel?[]? _baseCache;
    private SpreadsheetCellViewModel?[]? _mineCache;

    public DeferredSpreadsheetCellPair(CompactTabularCellList compact)
    {
        _compact = compact;
        BaseCells = new SideView(this, isBaseSide: true);
        MineCells = new SideView(this, isBaseSide: false);
    }

    public CompactTabularCellList Compact => _compact;

    public IReadOnlyList<SpreadsheetCellViewModel> BaseCells { get; }

    public IReadOnlyList<SpreadsheetCellViewModel> MineCells { get; }

    private SpreadsheetCellViewModel GetCell(int index, bool isBaseSide)
    {
        if (isBaseSide)
        {
            if (_baseCache is not null && _baseCache[index] is { } cachedBase)
            {
                return cachedBase;
            }
        }
        else if (_mineCache is not null && _mineCache[index] is { } cachedMine)
        {
            return cachedMine;
        }

        var raw = _compact.GetRaw(index);
        var oldText = raw.OldValue ?? string.Empty;
        var newText = raw.NewValue ?? string.Empty;
        var canShare = raw.Kind == DiffKind.Unchanged
            && _compact.HasSameAddress(index)
            && string.Equals(raw.OldValue, raw.NewValue, StringComparison.Ordinal)
            && string.Equals(raw.OldDetails, raw.NewDetails, StringComparison.Ordinal);
        if (canShare)
        {
            var shared = new SpreadsheetCellViewModel(
                _compact.GetOldAddress(index) ?? string.Empty,
                oldText,
                raw.OldDetails,
                raw.Kind);
            _baseCache ??= new SpreadsheetCellViewModel?[_compact.Count];
            _mineCache ??= new SpreadsheetCellViewModel?[_compact.Count];
            _baseCache[index] = shared;
            _mineCache[index] = shared;
            return shared;
        }

        if (raw.Kind == DiffKind.Unchanged)
        {
            var address = (isBaseSide ? _compact.GetOldAddress(index) : _compact.GetNewAddress(index)) ?? string.Empty;
            var text = isBaseSide ? oldText : newText;
            var rawDetails = isBaseSide ? raw.OldDetails : raw.NewDetails;
            var cell = new SpreadsheetCellViewModel(address, text, rawDetails, raw.Kind);
            if (isBaseSide)
            {
                _baseCache ??= new SpreadsheetCellViewModel?[_compact.Count];
                _baseCache[index] = cell;
            }
            else
            {
                _mineCache ??= new SpreadsheetCellViewModel?[_compact.Count];
                _mineCache[index] = cell;
            }

            return cell;
        }

        var inlineDiff = ComparisonPresentationBuilder.BuildInlineDiff(raw.Kind, oldText, newText);
        var oldDetailsText = ComparisonPresentationBuilder.GetCellDetailsText(oldText, raw.OldDetails);
        var newDetailsText = ComparisonPresentationBuilder.GetCellDetailsText(newText, raw.NewDetails);
        var detailsInlineDiff = string.Equals(oldText, oldDetailsText, StringComparison.Ordinal)
            && string.Equals(newText, newDetailsText, StringComparison.Ordinal)
            ? inlineDiff
            : ComparisonPresentationBuilder.BuildInlineDiff(raw.Kind, oldDetailsText, newDetailsText);
        var isContentReplacement = raw.Kind == DiffKind.Modified
            && ((raw.ChangeFlags & (SpreadsheetCellChange.Value | SpreadsheetCellChange.Formula)) != 0
                || (raw.ChangeFlags == SpreadsheetCellChange.None
                    && (!string.Equals(oldText, newText, StringComparison.Ordinal)
                        || !string.Equals(oldDetailsText, newDetailsText, StringComparison.Ordinal))));
        var oldAddress = _compact.GetOldAddress(index);
        var newAddress = _compact.GetNewAddress(index);
        var baseCell = new SpreadsheetCellViewModel(
            oldAddress ?? string.Empty,
            oldText,
            oldDetailsText,
            ComparisonPresentationBuilder.BuildCellToolTip(oldAddress, oldText, raw.OldDetails),
            raw.Kind,
            inlineDiff.OldSegments,
            detailsInlineDiff.OldSegments)
        {
            IsContentReplacement = isContentReplacement
        };
        var mineCell = new SpreadsheetCellViewModel(
            newAddress ?? string.Empty,
            newText,
            newDetailsText,
            ComparisonPresentationBuilder.BuildCellToolTip(newAddress, newText, raw.NewDetails),
            raw.Kind,
            inlineDiff.NewSegments,
            detailsInlineDiff.NewSegments)
        {
            IsContentReplacement = isContentReplacement
        };
        _baseCache ??= new SpreadsheetCellViewModel?[_compact.Count];
        _mineCache ??= new SpreadsheetCellViewModel?[_compact.Count];
        _baseCache[index] = baseCell;
        _mineCache[index] = mineCell;
        return isBaseSide ? baseCell : mineCell;
    }

    internal sealed class SideView(DeferredSpreadsheetCellPair owner, bool isBaseSide)
        : IReadOnlyList<SpreadsheetCellViewModel>
    {
        public CompactTabularCellList Compact => owner._compact;

        public int Count => owner._compact.Count;

        public SpreadsheetCellViewModel this[int index] => owner.GetCell(index, isBaseSide);

        public IEnumerator<SpreadsheetCellViewModel> GetEnumerator()
        {
            for (var index = 0; index < owner._compact.Count; index++)
            {
                yield return owner.GetCell(index, isBaseSide);
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

public sealed record SpreadsheetRowViewModel(
    string StableId,
    int? BaseRowNumber,
    int? MineRowNumber,
    DiffKind Kind,
    IReadOnlyList<SpreadsheetCellViewModel> BaseCells,
    IReadOnlyList<SpreadsheetCellViewModel> MineCells)
{
    private static readonly string?[] RowNumberStrings = new string?[65536];

    public bool IsCollapsed { get; init; }

    public int HiddenCount { get; init; }

    public string CollapsedLabel { get; init; } = string.Empty;

    public IRelayCommand? ExpandCommand { get; init; }

    public string BaseRowNumberText => FormatRowNumber(BaseRowNumber);

    public string MineRowNumberText => FormatRowNumber(MineRowNumber);

    public string KindLabel => DiffRowViewModel.Localize(Kind);

    internal static string FormatRowNumber(int? rowNumber)
    {
        if (rowNumber is not { } value)
        {
            return string.Empty;
        }

        if ((uint)value < (uint)RowNumberStrings.Length)
        {
            return RowNumberStrings[value] ??= value.ToString(CultureInfo.InvariantCulture);
        }

        return value.ToString(CultureInfo.CurrentCulture);
    }

    internal bool IsDeferred => BaseCells is DeferredSpreadsheetCellPair.SideView;

    internal bool TryGetFastUnchangedCell(bool isBaseSide, int columnIndex, out string text)
    {
        var cells = isBaseSide ? BaseCells : MineCells;
        if (cells is DeferredSpreadsheetCellPair.SideView deferred
            && (uint)columnIndex < (uint)deferred.Compact.Count)
        {
            var raw = deferred.Compact.GetRaw(columnIndex);
            if (raw.Kind == DiffKind.Unchanged)
            {
                text = (isBaseSide ? raw.OldValue : raw.NewValue) ?? string.Empty;
                return true;
            }
        }

        text = string.Empty;
        return false;
    }

    internal bool TryGetDeferredToolTip(bool isBaseSide, int columnIndex, out string? toolTip)
    {
        var cells = isBaseSide ? BaseCells : MineCells;
        if (cells is DeferredSpreadsheetCellPair.SideView deferred
            && (uint)columnIndex < (uint)deferred.Compact.Count)
        {
            var raw = deferred.Compact.GetRaw(columnIndex);
            var address = isBaseSide
                ? deferred.Compact.GetOldAddress(columnIndex)
                : deferred.Compact.GetNewAddress(columnIndex);
            var text = (isBaseSide ? raw.OldValue : raw.NewValue) ?? string.Empty;
            var details = isBaseSide ? raw.OldDetails : raw.NewDetails;
            toolTip = ComparisonPresentationBuilder.BuildCellToolTip(address, text, details);
            return true;
        }

        toolTip = null;
        return false;
    }

    internal bool TryGetDragCell(
        int columnIndex,
        bool isBaseSide,
        out string text,
        out DiffKind emphasisKind,
        out IReadOnlyList<InlineDiffSegment>? segments)
    {
        if (TryGetFastUnchangedCell(isBaseSide, columnIndex, out text))
        {
            emphasisKind = DiffKind.Unchanged;
            segments = null;
            return true;
        }

        var cells = isBaseSide ? BaseCells : MineCells;
        if ((uint)columnIndex < (uint)cells.Count)
        {
            var value = cells[columnIndex];
            emphasisKind = SpreadsheetCellViewModel.GetEmphasisKind(
                value.Kind,
                value.IsContentReplacement,
                isBaseSide);
            text = value.Text;
            segments = emphasisKind != DiffKind.Unchanged ? value.Segments : null;
            return true;
        }

        text = string.Empty;
        emphasisKind = DiffKind.Unchanged;
        segments = null;
        return false;
    }

    internal int FindFirstChangedColumn()
    {
        if (BaseCells is DeferredSpreadsheetCellPair.SideView deferred)
        {
            var compact = deferred.Compact;
            for (var index = 0; index < compact.Count; index++)
            {
                if (compact.GetRaw(index).Kind != DiffKind.Unchanged)
                {
                    return index;
                }
            }

            return 0;
        }

        var count = Math.Min(BaseCells.Count, MineCells.Count);
        for (var index = 0; index < count; index++)
        {
            if (BaseCells[index].HasDifference || MineCells[index].HasDifference)
            {
                return index;
            }
        }

        return 0;
    }

    internal bool MatchesSearch(int columnIndex, string query, StringComparison comparison, bool differencesOnly)
    {
        if (BaseCells is DeferredSpreadsheetCellPair.SideView deferred)
        {
            var raw = deferred.Compact.GetRaw(columnIndex);
            if (differencesOnly && raw.Kind == DiffKind.Unchanged)
            {
                return false;
            }

            var oldDetails = string.IsNullOrWhiteSpace(raw.OldDetails)
                ? raw.OldValue ?? string.Empty
                : raw.OldDetails;
            if (oldDetails.Contains(query, comparison))
            {
                return true;
            }

            var newDetails = string.IsNullOrWhiteSpace(raw.NewDetails)
                ? raw.NewValue ?? string.Empty
                : raw.NewDetails;
            return !ReferenceEquals(newDetails, oldDetails) && newDetails.Contains(query, comparison);
        }

        var before = BaseCells[columnIndex];
        var after = MineCells[columnIndex];
        if (differencesOnly && !before.HasDifference && !after.HasDifference)
        {
            return false;
        }

        return before.DetailsText.Contains(query, comparison)
            || after.DetailsText.Contains(query, comparison);
    }

    internal string JoinSideText(bool isBaseSide)
    {
        if (IsCollapsed)
        {
            return CollapsedLabel;
        }

        if (BaseCells is DeferredSpreadsheetCellPair.SideView deferred)
        {
            var compact = deferred.Compact;
            if (compact.Count == 0)
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            for (var index = 0; index < compact.Count; index++)
            {
                if (index > 0)
                {
                    builder.Append('\t');
                }

                var raw = compact.GetRaw(index);
                builder.Append(isBaseSide ? raw.OldValue ?? string.Empty : raw.NewValue ?? string.Empty);
            }

            return builder.ToString();
        }

        var cells = isBaseSide ? BaseCells : MineCells;
        return string.Join('\t', cells.Select(cell => cell.Text));
    }
}

public sealed record SpreadsheetCellSelectionViewModel(
    string RowStableId,
    int ColumnIndex,
    string ColumnKey,
    string BaseAddress,
    string MineAddress,
    string BaseText,
    string MineText,
    DiffKind Kind,
    IReadOnlyList<InlineDiffSegment> BaseSegments,
    IReadOnlyList<InlineDiffSegment> MineSegments)
{
    private const int MaximumPreviewLength = 160;
    private const int MaximumPreviewSegments = 16;
    private static readonly SearchValues<char> LineEndings = SearchValues.Create("\r\n\f\u0085\u2028\u2029");
    private static readonly InlineDiffSegment PreviewEllipsis = new("…", false);

    public bool IsContentReplacement { get; init; }
    public string PreviewAddress => ColumnIndex >= 0 ? $"{BaseAddress} ↔ {MineAddress}" : ColumnKey;
    public DiffKind BaseEmphasisKind => SpreadsheetCellViewModel.GetEmphasisKind(Kind, IsContentReplacement, isBaseSide: true);
    public DiffKind MineEmphasisKind => SpreadsheetCellViewModel.GetEmphasisKind(Kind, IsContentReplacement, isBaseSide: false);
    public InlineDiffContent BasePreview => new(BaseEmphasisKind, ToSingleLine(BaseSegments));
    public InlineDiffContent MinePreview => new(MineEmphasisKind, ToSingleLine(MineSegments));
    public InlineDiffContent BaseDetails => new(BaseEmphasisKind, BaseSegments);
    public InlineDiffContent MineDetails => new(MineEmphasisKind, MineSegments);

    private static IReadOnlyList<InlineDiffSegment> ToSingleLine(IReadOnlyList<InlineDiffSegment> segments)
    {
        // Most selections already consist of short, single-line segments.
        var remaining = MaximumPreviewLength;
        if (segments.Count <= MaximumPreviewSegments)
        {
            for (var index = 0; index < segments.Count; index++)
            {
                var text = segments[index].Text;
                if (text.Length > remaining || text.AsSpan().ContainsAny(LineEndings)) return BuildPreview(segments);
                remaining -= text.Length;
            }
            return segments;
        }
        return BuildPreview(segments);
    }

    private static List<InlineDiffSegment> BuildPreview(IReadOnlyList<InlineDiffSegment> segments)
    {
        var preview = new List<InlineDiffSegment>(Math.Min(segments.Count, MaximumPreviewSegments));
        var remaining = MaximumPreviewLength - 1;
        var index = 0;
        for (; index < segments.Count && preview.Count < MaximumPreviewSegments - 1; index++)
        {
            var segment = segments[index];
            if (segment.Text.Length == 0) continue;
            if (segment.Text.Length > remaining)
            {
                var length = TextElementPrefixLength(segment.Text, remaining);
                if (length > 0)
                    preview.Add(segment with { Text = segment.Text[..length].ReplaceLineEndings(" ") });
                break;
            }

            var text = segment.Text.ReplaceLineEndings(" ");
            preview.Add(ReferenceEquals(text, segment.Text) ? segment : segment with { Text = text });
            remaining -= text.Length;
        }

        if (index < segments.Count) preview.Add(PreviewEllipsis);
        return preview;
    }

    private static int TextElementPrefixLength(string text, int limit)
    {
        var length = 0;
        while (length < limit)
        {
            var next = StringInfo.GetNextTextElementLength(text.AsSpan(length));
            if (length + next > limit) break;
            length += next;
        }
        return length;
    }
}

internal sealed record SpreadsheetSectionViewModel(
    string Name,
    IReadOnlyList<SpreadsheetColumnViewModel> Columns,
    IReadOnlyList<SpreadsheetRowViewModel> Rows,
    int FrozenColumns = 1,
    int FrozenHeaderRows = 0);
