using Differ.Core.Algorithms;

namespace Differ.Core.Tests;

public sealed class SequenceAlignerTests
{
    private static readonly string[] UnrelatedOldItems = ["old"];
    private static readonly string[] UnrelatedNewItems = ["new"];

    [Fact]
    public void AlignIdentifiesEqualModifiedAndAddedItems()
    {
        var oldItems = new[] { "alpha", "bravo", "charlie" };
        var newItems = new[] { "alpha", "bravo changed", "charlie", "delta" };

        var result = SequenceAligner.Align(
            oldItems,
            newItems,
            value => value,
            (left, right) => left[0] == right[0] ? 0.8 : 0,
            replacementThreshold: 0.5);

        Assert.Collection(
            result,
            item => Assert.Equal(SequenceMatchKind.Equal, item.Kind),
            item =>
            {
                Assert.Equal(SequenceMatchKind.Modified, item.Kind);
                Assert.Equal("bravo", item.OldItem);
                Assert.Equal("bravo changed", item.NewItem);
            },
            item => Assert.Equal(SequenceMatchKind.Equal, item.Kind),
            item =>
            {
                Assert.Equal(SequenceMatchKind.Added, item.Kind);
                Assert.Equal("delta", item.NewItem);
            });
    }

    [Fact]
    public void AlignDoesNotForceUnrelatedItemsIntoModification()
    {
        var result = SequenceAligner.Align(
            UnrelatedOldItems,
            UnrelatedNewItems,
            value => value,
            (_, _) => 0,
            replacementThreshold: 0.5);

        Assert.Equal(2, result.Count);
        Assert.Contains(result, item => item.Kind == SequenceMatchKind.Deleted);
        Assert.Contains(result, item => item.Kind == SequenceMatchKind.Added);
    }

    [Theory]
    [InlineData(1_999)]
    [InlineData(2_000)]
    [InlineData(3_000)]
    public void MovingLastItemToFrontKeepsAllRemainingMatches(int size)
    {
        var before = Enumerable.Range(0, size).Select(i => $"row-{i}").ToArray();
        string[] after = [before[^1], .. before[..^1]];

        var result = SequenceAligner.Align(before, after, value => value);

        Assert.Equal(size + 1, result.Count);
        Assert.Equal(SequenceMatchKind.Added, result[0].Kind);
        Assert.Equal(before[^1], result[0].NewItem);
        Assert.Equal(SequenceMatchKind.Deleted, result[^1].Kind);
        Assert.Equal(before[^1], result[^1].OldItem);
        for (var index = 0; index < size - 1; index++)
        {
            var match = result[index + 1];
            Assert.Equal(SequenceMatchKind.Equal, match.Kind);
            Assert.Equal(index, match.OldIndex);
            Assert.Equal(index + 1, match.NewIndex);
            Assert.Equal(before[index], match.NewItem);
        }
    }

    [Fact]
    public void LargeRepeatedKeysDoNotBecomeReplacementsWhenOnlyEdgesDiffer()
    {
        var before = Enumerable.Repeat("same", 3_000).ToArray();
        var after = before.ToArray();
        after[0] = "first";
        after[^1] = "last";
        var similarities = 0;

        var result = SequenceAligner.Align(before, after, value => value,
            (_, _) => { similarities++; return 1; });

        Assert.Equal(2, similarities);
        Assert.Equal(3_000, result.Count);
        Assert.Equal(SequenceMatchKind.Modified, result[0].Kind);
        Assert.Equal(SequenceMatchKind.Modified, result[^1].Kind);
        Assert.All(result.Skip(1).SkipLast(1), match =>
        {
            Assert.Equal(SequenceMatchKind.Equal, match.Kind);
            Assert.Equal(match.OldIndex, match.NewIndex);
        });
    }

    [Fact]
    public void InsertedRowBeforeRepeatedRunKeepsAlignmentThroughNextAnchor()
    {
        var repeated = Enumerable.Range(0, 3_000).Select(index => index % 2 == 0 ? "A" : "B");
        string[] before = ["heading", .. repeated, "anchor", "old"];
        string[] after = ["heading", "inserted", .. repeated, "anchor", "new"];

        var matches = SequenceAligner.Align(before, after, value => value);

        Assert.Equal(3_004, matches.Count);
        Assert.Equal(SequenceMatchKind.Added, matches[1].Kind);
        Assert.Equal("inserted", matches[1].NewItem);
        Assert.All(matches.Skip(2).SkipLast(1), match =>
        {
            Assert.Equal(SequenceMatchKind.Equal, match.Kind);
            Assert.Equal(match.OldIndex + 1, match.NewIndex);
        });
        Assert.Equal(SequenceMatchKind.Modified, matches[^1].Kind);
    }

    [Fact]
    public void StableSubsequenceIsStrictAndKeepsLaterLongerRun()
    {
        int[] positions = [5, 0, 1, 1, 2, 3, 4];
        var stable = SequenceAligner.LongestIncreasingSubsequenceMask(positions);
        Assert.Equal([0, 1, 2, 3, 4], positions.Where((_, index) => stable[index]));
        Assert.Empty(SequenceAligner.LongestIncreasingSubsequenceMask([]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationStopsMaterializationAndReplacementScoring(bool duringScoring)
    {
        var before = Enumerable.Repeat("old", 3_000).ToArray();
        var after = Enumerable.Repeat("new", 3_000).ToArray();
        using var source = new CancellationTokenSource();
        var keyCalls = 0;
        var similarityCalls = 0;

        Assert.Throws<OperationCanceledException>(() => SequenceAligner.Align(before, after,
            value =>
            {
                if (++keyCalls == 40 && !duringScoring) source.Cancel();
                return value;
            },
            (_, _) =>
            {
                if (++similarityCalls == 40) source.Cancel();
                return 1;
            }, cancellationToken: source.Token));
        Assert.Equal(duringScoring ? 6_000 : 40, keyCalls);
        Assert.Equal(duringScoring ? 40 : 0, similarityCalls);
    }

    [Fact]
    public void AlignHandlesLargeUnrelatedSequences()
    {
        var oldItems = Enumerable
            .Range(0, 3_000)
            .Select(index => $"old-{index}")
            .ToArray();
        var newItems = Enumerable
            .Range(0, 3_000)
            .Select(index => $"new-{index}")
            .ToArray();

        var result = SequenceAligner.Align(
            oldItems,
            newItems,
            value => value,
            (_, _) => 1,
            replacementThreshold: 0.5);

        Assert.Equal(3_000, result.Count);
        Assert.All(result, item =>
            Assert.Equal(SequenceMatchKind.Modified, item.Kind));
    }
}
