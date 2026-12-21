using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Differ.App.Controls;
using Differ.App.ViewModels;
using Differ.Core.Algorithms;
using Differ.Core.Models;

namespace Differ.App.Tests;

public sealed class WordTableSideRegressionTests
{
    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void FirstLayoutShowsEachSidesTextTooltipAndHighlight(string theme)
    {
        ThemeTestSupport.RunSta(() =>
        {
            var presenter = CreatePresenter(theme);
            var (left, right) = Present(presenter, DiffKind.Modified, "旧版本", "新版本");

            AssertCell(left, "旧版本", "Diff.WordPane.Modified");
            AssertCell(right, "新版本", "Diff.WordPane.Modified");
            AssertRun(left, "旧", "Diff.Inline.Deleted.Brush");
            AssertRun(right, "新", "Diff.Inline.WordAdded.Brush");
            AssertRun(left, "版本", "InkBrush");
            AssertRun(right, "版本", "InkBrush");
        });
    }

    [Theory]
    [InlineData(DiffKind.Added, "", "新增", "PanelBrush", "Diff.WordPane.Mine.Added")]
    [InlineData(DiffKind.Deleted, "删除", "", "Diff.WordPane.Base.Deleted", "PanelBrush")]
    public void OneSidedChangesKeepTheOppositeCellEmpty(
        DiffKind kind, string oldText, string newText, string leftBackground, string rightBackground)
    {
        ThemeTestSupport.RunSta(() =>
        {
            var (left, right) = Present(CreatePresenter("Light"), kind, oldText, newText);
            AssertCell(left, oldText, leftBackground);
            AssertCell(right, newText, rightBackground);
        });
    }

    [Fact]
    public void ChangingSideAfterBindingRefreshesTheCellAndPreservesRecycling()
    {
        ThemeTestSupport.RunSta(() =>
        {
            var presenter = CreatePresenter("Light");
            var right = Present(presenter, DiffKind.Modified, "甲", "乙").Right;
            var slot = Assert.IsAssignableFrom<Border>(right.Parent);
            var panel = Assert.IsType<WordTableSidePanel>(slot.Parent);

            panel.Side = WordDiffSide.Base;
            AssertCell(right, "甲", "Diff.WordPane.Modified");
            AssertRun(right, "甲", "Diff.Inline.Deleted.Brush");

            panel.Side = WordDiffSide.Mine;
            AssertCell(right, "乙", "Diff.WordPane.Modified");
            AssertRun(right, "乙", "Diff.Inline.WordAdded.Brush");

            var next = Present(presenter, DiffKind.Modified, "丙", "丁").Right;
            Assert.Same(right, next);
            AssertCell(next, "丁", "Diff.WordPane.Modified");
            AssertRun(next, "丁", "Diff.Inline.WordAdded.Brush");
        });
    }

    [Fact]
    public void ReusedCellsRefreshBothSidesAndClearOldHighlights()
    {
        ThemeTestSupport.RunSta(() =>
        {
            var presenter = CreatePresenter("Light");
            var first = Present(presenter, DiffKind.Unchanged, "标题", "标题");
            var (left, right) = Present(presenter, DiffKind.Modified, "甲", "乙");
            Assert.Same(first.Left, left);
            Assert.Same(first.Right, right);
            AssertCell(left, "甲", "Diff.WordPane.Modified");
            AssertCell(right, "乙", "Diff.WordPane.Modified");
            AssertRun(left, "甲", "Diff.Inline.Deleted.Brush");
            AssertRun(right, "乙", "Diff.Inline.WordAdded.Brush");

            var last = Present(presenter, DiffKind.Unchanged, "末行", "末行");
            AssertCell(last.Left, "末行", "PanelBrush");
            AssertCell(last.Right, "末行", "PanelBrush");
            AssertRun(last.Left, "末行", "InkBrush");
            AssertRun(last.Right, "末行", "InkBrush");
        });
    }

    private static ContentPresenter CreatePresenter(string theme)
    {
        var view = new WordDiffView();
        var presenter = new ContentPresenter
        {
            ContentTemplate = Assert.IsType<DataTemplate>(view.Resources["WordTableRowTemplate"])
        };
        presenter.Resources.MergedDictionaries.Add(ThemeTestSupport.Load($"Themes/{theme}.xaml"));
        return presenter;
    }

    private static (WordInlineDiffTextBlock Left, WordInlineDiffTextBlock Right) Present(
        ContentPresenter presenter, DiffKind kind, string oldText, string newText)
    {
        var diff = InlineTextDiffer.Compare(oldText, newText);
        var row = new TextDiffRowViewModel(
            "cell", kind, kind == DiffKind.Added ? null : 1, kind == DiffKind.Deleted ? null : 1,
            oldText, newText, diff.OldSegments, diff.NewSegments)
        {
            Metadata = new Dictionary<string, string> { ["word.alignedTableKey"] = "table" }
        };

        // A live presenter can bind cells during template construction, before Side is set.
        presenter.Content = Assert.Single(WordDisplayRowViewModel.Build([row]));
        presenter.Measure(new Size(720, 120));
        presenter.Arrange(new Rect(0, 0, 720, 120));
        presenter.UpdateLayout();
        var grid = Assert.IsType<Grid>(VisualTreeHelper.GetChild(presenter, 0));
        return (CellAt(0), CellAt(2));

        WordInlineDiffTextBlock CellAt(int column)
        {
            var pane = Assert.Single(grid.Children.OfType<Border>(), item => Grid.GetColumn(item) == column);
            var panel = Assert.IsType<WordTableSidePanel>(pane.Child);
            var slot = Assert.IsAssignableFrom<Border>(panel.Children[0]);
            return Assert.IsType<WordInlineDiffTextBlock>(slot.Child);
        }
    }

    private static void AssertCell(WordInlineDiffTextBlock cell, string expected, string backgroundKey)
    {
        Assert.Equal(expected, new TextRange(cell.ContentStart, cell.ContentEnd).Text);
        Assert.Equal(expected, cell.ToolTip);
        var border = Assert.IsAssignableFrom<Border>(cell.Parent);
        Assert.Same(cell.FindResource(backgroundKey), border.Background);
    }

    private static void AssertRun(WordInlineDiffTextBlock cell, string text, string foregroundKey)
    {
        var run = Assert.Single(cell.Inlines.OfType<Run>(), item => item.Text == text);
        Assert.Same(cell.FindResource(foregroundKey), run.Foreground);
    }
}
