using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Differ.App.Resources;
using Differ.Core.Algorithms;
using Differ.Core.Models;

namespace Differ.App.Controls;

/// <summary>
/// Ordinary and indented Word paragraphs use lightweight read-only presenters
/// (TextBlock for zero indent, TextFormatter for positive/hanging indent).
/// A RichTextBox FlowDocument is created only when the user explicitly requests
/// in-paragraph character selection, and released on recycle.
/// </summary>
public sealed class WordParagraphHost : ContentControl
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(nameof(Segments),
        typeof(IReadOnlyList<InlineDiffSegment>), typeof(WordParagraphHost), new PropertyMetadata(null, OnSegmentsChanged));
    public static readonly DependencyProperty DiffKindProperty = DependencyProperty.Register(nameof(DiffKind),
        typeof(DiffKind), typeof(WordParagraphHost), new PropertyMetadata(DiffKind.Unchanged, OnAppearanceChanged));
    public static readonly DependencyProperty SideProperty = DependencyProperty.Register(nameof(Side),
        typeof(WordDiffSide), typeof(WordParagraphHost), new PropertyMetadata(WordDiffSide.Base, OnAppearanceChanged));
    public static readonly DependencyProperty FirstLineIndentProperty = DependencyProperty.Register(nameof(FirstLineIndent),
        typeof(double), typeof(WordParagraphHost), new PropertyMetadata(0d, OnLayoutChanged));
    public static readonly DependencyProperty LineHeightProperty = DependencyProperty.Register(nameof(LineHeight),
        typeof(double), typeof(WordParagraphHost), new PropertyMetadata(24d, OnLayoutChanged));
    public static readonly DependencyProperty TextAlignmentProperty = DependencyProperty.Register(nameof(TextAlignment),
        typeof(TextAlignment), typeof(WordParagraphHost), new PropertyMetadata(TextAlignment.Left, OnLayoutChanged));
    private WordInlineDiffTextBlock? _plain;
    private WordIndentedTextElement? _indented;
    private WordParagraphPresenter? _rich;
    private bool _selectingCharacters;

    public WordParagraphHost()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Top;
        Focusable = false;
        ToolTip = WordReviewStrings.SelectCharactersHint;
        PreviewMouseLeftButtonDown += OnMouseDown;
        PreviewKeyDown += OnKeyDown;
        Loaded += (_, _) =>
        {
            if (Content is null)
            {
                ApplyContent();
            }
        };
        Unloaded += (_, _) =>
        {
            if (!_selectingCharacters) return;
            _selectingCharacters = false;
            ApplyContent();
        };
    }

    public IReadOnlyList<InlineDiffSegment>? Segments { get => (IReadOnlyList<InlineDiffSegment>?)GetValue(SegmentsProperty); set => SetValue(SegmentsProperty, value); }
    public DiffKind DiffKind { get => (DiffKind)GetValue(DiffKindProperty); set => SetValue(DiffKindProperty, value); }
    public WordDiffSide Side { get => (WordDiffSide)GetValue(SideProperty); set => SetValue(SideProperty, value); }
    public double FirstLineIndent { get => (double)GetValue(FirstLineIndentProperty); set => SetValue(FirstLineIndentProperty, value); }
    public double LineHeight { get => (double)GetValue(LineHeightProperty); set => SetValue(LineHeightProperty, value); }
    public TextAlignment TextAlignment { get => (TextAlignment)GetValue(TextAlignmentProperty); set => SetValue(TextAlignmentProperty, value); }

    public void EnableCharacterSelection()
    {
        _selectingCharacters = true;
        ApplyContent();
        var selected = _rich!;
        // ContentPresenter attaches the replacement on the next layout pass.
        // Focus after that pass so F2/context-menu activation works on the
        // first invocation rather than requiring a second pointer click.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (IsLoaded && ReferenceEquals(Content, selected)) selected.Focus();
        });
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs args)
    {
        if (args.ClickCount != 2 || _rich is not null) return;
        EnableCharacterSelection();
        args.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key != Key.F2) return;
        EnableCharacterSelection();
        args.Handled = true;
    }

    private static void OnSegmentsChanged(DependencyObject value, DependencyPropertyChangedEventArgs args)
    {
        var host = (WordParagraphHost)value;
        host._selectingCharacters = false;
        host.ApplyContent();
    }

    private static void OnLayoutChanged(DependencyObject value, DependencyPropertyChangedEventArgs args)
    {
        var host = (WordParagraphHost)value;
        if (args.Property == FirstLineIndentProperty || host.Content is null)
        {
            host.ApplyContent();
            return;
        }

        if (host._selectingCharacters && host._rich is not null)
        {
            if (args.Property == LineHeightProperty && host._rich.LineHeight != host.LineHeight)
                host._rich.LineHeight = host.LineHeight;
            else if (args.Property == TextAlignmentProperty && host._rich.TextAlignment != host.TextAlignment)
                host._rich.TextAlignment = host.TextAlignment;
        }
        else if (ReferenceEquals(host.Content, host._indented) && host._indented is not null)
        {
            if (args.Property == LineHeightProperty && host._indented.LineHeight != host.LineHeight)
                host._indented.LineHeight = host.LineHeight;
            else if (args.Property == TextAlignmentProperty && host._indented.TextAlignment != host.TextAlignment)
                host._indented.TextAlignment = host.TextAlignment;
        }
        else if (ReferenceEquals(host.Content, host._plain) && host._plain is not null)
        {
            if (args.Property == LineHeightProperty && host._plain.LineHeight != host.LineHeight)
                host._plain.LineHeight = host.LineHeight;
            else if (args.Property == TextAlignmentProperty && host._plain.TextAlignment != host.TextAlignment)
                host._plain.TextAlignment = host.TextAlignment;
        }
    }

    private static void OnAppearanceChanged(DependencyObject value, DependencyPropertyChangedEventArgs args) => ((WordParagraphHost)value).ApplyAppearance();

    private void ApplyContent()
    {
        var lineHeight = LineHeight;
        var textAlignment = TextAlignment;
        var firstLineIndent = FirstLineIndent;
        var segments = Segments;
        if (_selectingCharacters)
        {
            if (_rich is null)
            {
                _rich = new WordParagraphPresenter();
                // RichTextBox's default style overrides the foreground inherited from the host.
                _rich.SetBinding(ForegroundProperty, new Binding(nameof(Foreground)) { Source = this, Mode = BindingMode.OneWay });
            }
            if (_rich.LineHeight != lineHeight) _rich.LineHeight = lineHeight;
            if (_rich.TextAlignment != textAlignment) _rich.TextAlignment = textAlignment;
            if (_rich.FirstLineIndent != firstLineIndent) _rich.FirstLineIndent = firstLineIndent;
            if (!ReferenceEquals(_rich.Segments, segments)) _rich.Segments = segments;
            if (!ReferenceEquals(Content, _rich)) Content = _rich;
        }
        else if (Math.Abs(firstLineIndent) > 0.01)
        {
            _indented ??= new WordIndentedTextElement { VerticalAlignment = VerticalAlignment.Top };
            if (_indented.LineHeight != lineHeight) _indented.LineHeight = lineHeight;
            if (_indented.TextAlignment != textAlignment) _indented.TextAlignment = textAlignment;
            if (_indented.FirstLineIndent != firstLineIndent) _indented.FirstLineIndent = firstLineIndent;
            if (!ReferenceEquals(_indented.Segments, segments)) _indented.Segments = segments;
            if (!ReferenceEquals(Content, _indented)) Content = _indented;
            _rich = null;
        }
        else
        {
            _plain ??= new WordInlineDiffTextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top };
            if (_plain.LineHeight != lineHeight) _plain.LineHeight = lineHeight;
            if (_plain.TextAlignment != textAlignment) _plain.TextAlignment = textAlignment;
            if (!ReferenceEquals(_plain.Segments, segments)) _plain.Segments = segments;
            if (!ReferenceEquals(Content, _plain)) Content = _plain;
            // Release the document, text editor services and undo/selection
            // objects when the virtualized host switches to another paragraph.
            _rich = null;
        }
        ApplyAppearance();
    }

    private void ApplyAppearance()
    {
        var kind = DiffKind;
        var side = Side;
        if (_rich is not null)
        {
            if (_rich.DiffKind != kind) _rich.DiffKind = kind;
            if (_rich.Side != side) _rich.Side = side;
        }
        else if (ReferenceEquals(Content, _indented) && _indented is not null)
        {
            if (_indented.DiffKind != kind) _indented.DiffKind = kind;
            if (_indented.Side != side) _indented.Side = side;
        }
        else if (_plain is not null)
        {
            if (_plain.DiffKind != kind) _plain.DiffKind = kind;
            if (_plain.Side != side) _plain.Side = side;
        }
    }
}
