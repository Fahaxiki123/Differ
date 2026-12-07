using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using Differ.App.Services;
using Differ.Core.Algorithms;
using Differ.Core.Models;

namespace Differ.App.Controls;

/// <summary>
/// Lightweight TextFormatter-based renderer for Word paragraphs with real
/// first-line or hanging indentation. Avoids instantiating RichTextBox and
/// FlowDocument during scrolling and navigation on indented documents.
/// </summary>
public sealed class WordIndentedTextElement : FrameworkElement
{
    public static readonly DependencyProperty FontFamilyProperty =
        TextElement.FontFamilyProperty.AddOwner(
            typeof(WordIndentedTextElement),
            new FrameworkPropertyMetadata(
                SystemFonts.MessageFontFamily,
                FrameworkPropertyMetadataOptions.Inherits
                | FrameworkPropertyMetadataOptions.AffectsMeasure
                | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontSizeProperty =
        TextElement.FontSizeProperty.AddOwner(
            typeof(WordIndentedTextElement),
            new FrameworkPropertyMetadata(
                13.5d,
                FrameworkPropertyMetadataOptions.Inherits
                | FrameworkPropertyMetadataOptions.AffectsMeasure
                | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontStyleProperty =
        TextElement.FontStyleProperty.AddOwner(
            typeof(WordIndentedTextElement),
            new FrameworkPropertyMetadata(
                FontStyles.Normal,
                FrameworkPropertyMetadataOptions.Inherits
                | FrameworkPropertyMetadataOptions.AffectsMeasure
                | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FontWeightProperty =
        TextElement.FontWeightProperty.AddOwner(
            typeof(WordIndentedTextElement),
            new FrameworkPropertyMetadata(
                FontWeights.Normal,
                FrameworkPropertyMetadataOptions.Inherits
                | FrameworkPropertyMetadataOptions.AffectsMeasure
                | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner(
            typeof(WordIndentedTextElement),
            new FrameworkPropertyMetadata(
                TextElement.ForegroundProperty.DefaultMetadata.DefaultValue,
                FrameworkPropertyMetadataOptions.Inherits
                | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IReadOnlyList<InlineDiffSegment>),
        typeof(WordIndentedTextElement),
        new FrameworkPropertyMetadata(
            null,
            FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DiffKindProperty = DependencyProperty.Register(
        nameof(DiffKind),
        typeof(DiffKind),
        typeof(WordIndentedTextElement),
        new FrameworkPropertyMetadata(
            DiffKind.Unchanged,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SideProperty = DependencyProperty.Register(
        nameof(Side),
        typeof(WordDiffSide),
        typeof(WordIndentedTextElement),
        new FrameworkPropertyMetadata(
            WordDiffSide.Base,
            FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FirstLineIndentProperty = DependencyProperty.Register(
        nameof(FirstLineIndent),
        typeof(double),
        typeof(WordIndentedTextElement),
        new FrameworkPropertyMetadata(
            0d,
            FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineHeightProperty = DependencyProperty.Register(
        nameof(LineHeight),
        typeof(double),
        typeof(WordIndentedTextElement),
        new FrameworkPropertyMetadata(
            24d,
            FrameworkPropertyMetadataOptions.AffectsMeasure
            | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TextAlignmentProperty = DependencyProperty.Register(
        nameof(TextAlignment),
        typeof(TextAlignment),
        typeof(WordIndentedTextElement),
        new FrameworkPropertyMetadata(
            TextAlignment.Left,
            FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly DependencyProperty ThemeRevisionProperty = DependencyProperty.Register(
        "ThemeRevision",
        typeof(object),
        typeof(WordIndentedTextElement),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    [ThreadStatic]
    private static TextFormatter? s_formatter;
    private static readonly char[] LineBreakChars = ['\r', '\n'];
    private static TextFormatter SharedFormatter => s_formatter ??= TextFormatter.Create(TextFormattingMode.Display);

    private bool _hasCache;
    private RenderCacheKey _cachedKey;
    private Size _cachedSize;
    private DrawingGroup? _cachedDrawing;

    public WordIndentedTextElement()
    {
        Focusable = false;
        SetResourceReference(ThemeRevisionProperty, ThemeService.ThemeRevisionKey);
    }

    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontStyle FontStyle { get => (FontStyle)GetValue(FontStyleProperty); set => SetValue(FontStyleProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IReadOnlyList<InlineDiffSegment>? Segments { get => (IReadOnlyList<InlineDiffSegment>?)GetValue(SegmentsProperty); set => SetValue(SegmentsProperty, value); }
    public DiffKind DiffKind { get => (DiffKind)GetValue(DiffKindProperty); set => SetValue(DiffKindProperty, value); }
    public WordDiffSide Side { get => (WordDiffSide)GetValue(SideProperty); set => SetValue(SideProperty, value); }
    public double FirstLineIndent { get => (double)GetValue(FirstLineIndentProperty); set => SetValue(FirstLineIndentProperty, value); }
    public double LineHeight { get => (double)GetValue(LineHeightProperty); set => SetValue(LineHeightProperty, value); }
    public TextAlignment TextAlignment { get => (TextAlignment)GetValue(TextAlignmentProperty); set => SetValue(TextAlignmentProperty, value); }

    internal readonly record struct LinePlacement(double Left, double Top, double Width, double Height);

    internal IReadOnlyList<LinePlacement> MeasureLinePlacements(double width)
    {
        var placements = new List<LinePlacement>();
        FormatLines(width, null, placements);
        return placements;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        EnsureRenderCache(availableSize.Width);
        return _cachedSize;
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var width = ActualWidth > 0 ? ActualWidth : RenderSize.Width;
        if (width <= 0)
        {
            return;
        }

        // Transparent hit surface ensures double-click / context menu hit-tests
        // cleanly anywhere inside the paragraph bounds.
        drawingContext.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        EnsureRenderCache(width);
        if (_cachedDrawing is not null)
        {
            drawingContext.DrawDrawing(_cachedDrawing);
        }
    }

    private void EnsureRenderCache(double availableWidth)
    {
        var segments = Segments;
        if (segments is null || segments.Count == 0)
        {
            _hasCache = false;
            _cachedSize = new Size(0, 0);
            _cachedDrawing = null;
            return;
        }

        var fontSize = double.IsFinite(FontSize) && FontSize > 0 ? FontSize : 13.5d;
        var lineHeight = double.IsFinite(LineHeight) && LineHeight > 0 ? LineHeight : fontSize * 1.5;
        var indent = double.IsFinite(FirstLineIndent) ? FirstLineIndent : 0d;
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (!double.IsFinite(pixelsPerDip) || pixelsPerDip <= 0)
        {
            pixelsPerDip = 1d;
        }

        var family = FontFamily ?? SystemFonts.MessageFontFamily;
        var foreground = Foreground;
        var themeRevision = GetValue(ThemeRevisionProperty);
        var normalizedWidth = double.IsFinite(availableWidth) ? Math.Round(availableWidth, 2) : double.PositiveInfinity;
        var key = new RenderCacheKey(
            normalizedWidth,
            segments,
            DiffKind,
            Side,
            indent,
            lineHeight,
            TextAlignment,
            family,
            fontSize,
            FontStyle,
            FontWeight,
            foreground,
            themeRevision,
            pixelsPerDip);

        if (_hasCache && _cachedKey.Equals(key))
        {
            return;
        }

        var drawing = new DrawingGroup();
        Size measured;
        using (var context = drawing.Open())
        {
            measured = FormatLines(availableWidth, context, null);
        }

        drawing.Freeze();
        _cachedKey = key;
        _cachedSize = measured;
        _cachedDrawing = drawing;
        _hasCache = true;
    }

    private Size FormatLines(double availableWidth, DrawingContext? drawingContext, List<LinePlacement>? placements)
    {
        var segments = Segments;
        var fontSize = double.IsFinite(FontSize) && FontSize > 0 ? FontSize : 13.5d;
        var lineHeight = double.IsFinite(LineHeight) && LineHeight > 0 ? LineHeight : fontSize * 1.5;
        if (segments is null || segments.Count == 0)
        {
            return new Size(0, 0);
        }

        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (!double.IsFinite(pixelsPerDip) || pixelsPerDip <= 0)
        {
            pixelsPerDip = 1d;
        }

        var family = FontFamily ?? SystemFonts.MessageFontFamily;
        var normalTypeface = new Typeface(family, FontStyle, FontWeight, FontStretches.Normal);
        var changedTypeface = new Typeface(family, FontStyle, FontWeights.SemiBold, FontStretches.Normal);
        var normalBrush = Foreground
            ?? (TryFindResource("InkBrush") as Brush)
            ?? (TextElement.ForegroundProperty.DefaultMetadata.DefaultValue as Brush)!;
        var changedBrush = ResolveChangedBrush() ?? normalBrush;

        var normalProps = new SegmentRunProperties(normalTypeface, fontSize, normalBrush, pixelsPerDip);
        var changedProps = new SegmentRunProperties(changedTypeface, fontSize, changedBrush, pixelsPerDip);
        var source = new SegmentTextSource(segments, normalProps, changedProps, pixelsPerDip);
        if (source.TotalLength == 0)
        {
            return new Size(0, 0);
        }

        var indent = double.IsFinite(FirstLineIndent) ? FirstLineIndent : 0d;
        var firstOriginX = Math.Max(0d, indent);
        var nextOriginX = Math.Max(0d, -indent);
        var finiteWidth = double.IsFinite(availableWidth);
        var paragraphProps = new SegmentParagraphProperties(normalProps, TextAlignment, lineHeight);

        var formatter = SharedFormatter;
        var index = 0;
        var lineIndex = 0;
        var y = 0d;
        var maxWidth = 0d;
        TextLineBreak? previousBreak = null;

        while (index < source.TotalLength)
        {
            var originX = lineIndex == 0 ? firstOriginX : nextOriginX;
            var wrapWidth = finiteWidth ? Math.Max(1d, availableWidth - originX) : 0d;
            using var line = formatter.FormatLine(source, index, wrapWidth, paragraphProps, previousBreak);
            previousBreak?.Dispose();
            previousBreak = line.GetTextLineBreak();

            var actualHeight = Math.Max(lineHeight, line.Height);
            if (drawingContext is not null)
            {
                var baselineOffset = Math.Max(0d, (actualHeight - line.Height) / 2d);
                line.Draw(drawingContext, new Point(originX, y + baselineOffset), InvertAxes.None);
            }

            placements?.Add(new LinePlacement(originX + line.Start, y, line.WidthIncludingTrailingWhitespace, actualHeight));
            maxWidth = Math.Max(maxWidth, originX + line.WidthIncludingTrailingWhitespace);
            y += actualHeight;

            if (line.Length <= 0)
            {
                break;
            }

            index += line.Length;
            lineIndex++;
        }

        previousBreak?.Dispose();
        return new Size(finiteWidth ? Math.Min(availableWidth, maxWidth) : maxWidth, y);
    }

    private readonly record struct RenderCacheKey(
        double AvailableWidth,
        IReadOnlyList<InlineDiffSegment> Segments,
        DiffKind DiffKind,
        WordDiffSide Side,
        double FirstLineIndent,
        double LineHeight,
        TextAlignment TextAlignment,
        FontFamily FontFamily,
        double FontSize,
        FontStyle FontStyle,
        FontWeight FontWeight,
        Brush? Foreground,
        object? ThemeRevision,
        double PixelsPerDip);

    private Brush? ResolveChangedBrush()
    {
        var key = WordInlineDiffTextBlock.GetChangedForegroundKey(DiffKind, Side);
        return TryFindResource(key) as Brush;
    }

    private sealed class SegmentTextSource : TextSource
    {
        private readonly (string Text, bool IsChanged, int Start)[] _runs;
        private readonly TextRunProperties _normal;
        private readonly TextRunProperties _changed;

        public SegmentTextSource(
            IReadOnlyList<InlineDiffSegment> segments,
            TextRunProperties normal,
            TextRunProperties changed,
            double pixelsPerDip)
        {
            PixelsPerDip = pixelsPerDip;
            _normal = normal;
            _changed = changed;
            var runs = new List<(string Text, bool IsChanged, int Start)>(segments.Count);
            var offset = 0;
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                var text = WordInlineDiffTextBlock.FormatVisibleDiffText(segment);
                if (text.Length == 0)
                {
                    continue;
                }

                runs.Add((text, segment.IsChanged, offset));
                offset += text.Length;
            }

            _runs = runs.ToArray();
            TotalLength = offset;
        }

        public int TotalLength { get; }

        public override TextRun GetTextRun(int textSourceCharacterIndex)
        {
            if (textSourceCharacterIndex >= TotalLength)
            {
                return new TextEndOfParagraph(1);
            }

            // Binary search the segment covering textSourceCharacterIndex.
            var low = 0;
            var high = _runs.Length - 1;
            while (low <= high)
            {
                var mid = (low + high) / 2;
                var run = _runs[mid];
                if (textSourceCharacterIndex < run.Start)
                {
                    high = mid - 1;
                }
                else if (textSourceCharacterIndex >= run.Start + run.Text.Length)
                {
                    low = mid + 1;
                }
                else
                {
                    var localOffset = textSourceCharacterIndex - run.Start;
                    var text = run.Text;
                    if (text[localOffset] == '\n')
                    {
                        return new TextEndOfLine(1);
                    }

                    if (text[localOffset] == '\r')
                    {
                        var breakLength = localOffset + 1 < text.Length && text[localOffset + 1] == '\n' ? 2 : 1;
                        return new TextEndOfLine(breakLength);
                    }

                    var nextBreak = text.IndexOfAny(LineBreakChars, localOffset);
                    var length = nextBreak >= 0 ? nextBreak - localOffset : text.Length - localOffset;
                    return new TextCharacters(text, localOffset, length, run.IsChanged ? _changed : _normal);
                }
            }

            return new TextEndOfParagraph(1);
        }

        public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int textSourceCharacterIndexLimit)
        {
            return new TextSpan<CultureSpecificCharacterBufferRange>(
                0,
                new CultureSpecificCharacterBufferRange(CultureInfo.CurrentUICulture, CharacterBufferRange.Empty));
        }

        public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int textSourceCharacterIndex) =>
            textSourceCharacterIndex;
    }

    private sealed class SegmentRunProperties(
        Typeface typeface,
        double fontSize,
        Brush foreground,
        double pixelsPerDip) : TextRunProperties
    {
        public override Brush? BackgroundBrush => null;
        public override CultureInfo CultureInfo => CultureInfo.CurrentUICulture;
        public override double FontHintingEmSize => fontSize;
        public override double FontRenderingEmSize => fontSize;
        public override Brush ForegroundBrush => foreground;
        public override TextDecorationCollection? TextDecorations => null;
        public override TextEffectCollection? TextEffects => null;
        public override Typeface Typeface => typeface;
        public new double PixelsPerDip => pixelsPerDip;
    }

    private sealed class SegmentParagraphProperties(
        TextRunProperties defaultTextRunProperties,
        TextAlignment alignment,
        double lineHeight) : TextParagraphProperties
    {
        public override TextRunProperties DefaultTextRunProperties => defaultTextRunProperties;
        public override bool FirstLineInParagraph => false;
        public override FlowDirection FlowDirection => FlowDirection.LeftToRight;
        public override double Indent => 0d;
        public override double LineHeight => lineHeight;
        public override TextAlignment TextAlignment => alignment;
        public override TextMarkerProperties? TextMarkerProperties => null;
        public override TextWrapping TextWrapping => TextWrapping.Wrap;
    }
}
