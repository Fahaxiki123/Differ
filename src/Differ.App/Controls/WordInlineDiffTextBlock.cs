using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Differ.Core.Algorithms;
using Differ.Core.Models;

namespace Differ.App.Controls;

public enum WordDiffSide
{
    Base,
    Mine
}

public sealed class WordInlineDiffTextBlock : TextBlock
{
    private bool _hasChangedInlines;
    private string _lastPlainText = string.Empty;

    public static readonly DependencyProperty SegmentsProperty =
        DependencyProperty.Register(
            nameof(Segments),
            typeof(IEnumerable<InlineDiffSegment>),
            typeof(WordInlineDiffTextBlock),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.AffectsRender,
                OnContentPropertyChanged));

    public static readonly DependencyProperty DiffKindProperty =
        DependencyProperty.Register(
            nameof(DiffKind),
            typeof(DiffKind),
            typeof(WordInlineDiffTextBlock),
            new FrameworkPropertyMetadata(
                DiffKind.Unchanged,
                FrameworkPropertyMetadataOptions.AffectsRender,
                OnVisualPropertyChanged));

    public static readonly DependencyProperty SideProperty =
        DependencyProperty.Register(
            nameof(Side),
            typeof(WordDiffSide),
            typeof(WordInlineDiffTextBlock),
            new FrameworkPropertyMetadata(
                WordDiffSide.Base,
                FrameworkPropertyMetadataOptions.AffectsRender,
                OnVisualPropertyChanged));

    public IEnumerable<InlineDiffSegment>? Segments
    {
        get => (IEnumerable<InlineDiffSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public DiffKind DiffKind
    {
        get => (DiffKind)GetValue(DiffKindProperty);
        set => SetValue(DiffKindProperty, value);
    }

    public WordDiffSide Side
    {
        get => (WordDiffSide)GetValue(SideProperty);
        set => SetValue(SideProperty, value);
    }

    private static void OnContentPropertyChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs e)
    {
        ((WordInlineDiffTextBlock)dependencyObject).RebuildInlines();
    }

    private static void OnVisualPropertyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        var control = (WordInlineDiffTextBlock)dependencyObject;
        if (!control._hasChangedInlines)
        {
            return;
        }

        for (var inline = control.Inlines.FirstInline; inline is not null; inline = inline.NextInline)
        {
            if (inline is Run { Tag: true } run)
            {
                control.ApplyChangedStyle(run);
            }
        }
    }

    private void RebuildInlines()
    {
        if (Segments is not IReadOnlyList<InlineDiffSegment> segments
            || segments.Count == 0)
        {
            SetPlainText(string.Empty);
            return;
        }

        if (segments.Count == 1 && !segments[0].IsChanged)
        {
            SetPlainText(segments[0].Text);
            return;
        }

        var hasChanged = false;
        for (var index = 0; index < segments.Count; index++)
        {
            if (segments[index].IsChanged)
            {
                hasChanged = true;
                break;
            }
        }

        if (!hasChanged)
        {
            var totalLength = 0;
            for (var index = 0; index < segments.Count; index++)
            {
                totalLength += segments[index].Text.Length;
            }

            SetPlainText(string.Create(totalLength, segments, static (span, items) =>
            {
                var offset = 0;
                for (var index = 0; index < items.Count; index++)
                {
                    var text = items[index].Text;
                    text.AsSpan().CopyTo(span.Slice(offset, text.Length));
                    offset += text.Length;
                }
            }));
            return;
        }

        Inlines.Clear();
        Text = string.Empty;
        _lastPlainText = string.Empty;
        _hasChangedInlines = true;
        foreach (var segment in segments)
        {
            var run = new Run(FormatVisibleDiffText(segment)) { Tag = segment.IsChanged };
            if (segment.IsChanged)
            {
                ApplyChangedStyle(run);
            }

            Inlines.Add(run);
        }
    }

    private void SetPlainText(string value)
    {
        // Accessing Inlines forces WPF to allocate a rich TextContainer even
        // when empty. Unchanged Word paragraphs stay on the plain Text path.
        if (_hasChangedInlines)
        {
            Inlines.Clear();
            _hasChangedInlines = false;
            _lastPlainText = string.Empty;
        }
        else if (string.Equals(_lastPlainText, value, StringComparison.Ordinal))
        {
            return;
        }

        _lastPlainText = value;
        Text = value;
    }

    internal static string GetChangedForegroundKey(DiffKind diffKind, WordDiffSide side) => diffKind switch
    {
        DiffKind.Added => "Diff.Inline.WordAdded.Brush",
        DiffKind.Deleted => "Diff.Inline.Deleted.Brush",
        DiffKind.Moved => "Diff.Inline.Moved.Brush",
        DiffKind.Conflict => "Diff.Inline.Conflict.Brush",
        _ => side == WordDiffSide.Base
            ? "Diff.Inline.Deleted.Brush"
            : "Diff.Inline.WordAdded.Brush"
    };

    internal static string FormatVisibleDiffText(InlineDiffSegment segment)
    {
        if (!segment.IsChanged || segment.Text.Length == 0 || !SemanticTextNormalizer.IsBlank(segment.Text))
        {
            return segment.Text;
        }

        // Make changed whitespace-only runs (e.g. strict whitespace mode or
        // broken English word boundaries) visible without adding a second layer.
        var chars = new char[segment.Text.Length];
        for (var index = 0; index < segment.Text.Length; index++)
        {
            chars[index] = segment.Text[index] switch
            {
                '\n' => '↵',
                '\r' => '↵',
                '\t' => '→',
                _ => '·'
            };
        }

        return new string(chars);
    }

    private void ApplyChangedStyle(Run run)
    {
        run.FontWeight = FontWeights.SemiBold;
        run.SetResourceReference(TextElement.ForegroundProperty, GetChangedForegroundKey(DiffKind, Side));
    }
}
