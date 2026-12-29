using Differ.Core.Algorithms;
using Differ.Core.External;
using Differ.Core.Security;

namespace Differ.Core.Tests;

public sealed class SnapshotBudgetTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Differ-snapshot-budget-");
    private readonly ExternalDiffRequest _request;

    public SnapshotBudgetTests()
    {
        _request = new ExternalDiffRequest
        {
            BaseFilePath = Path.Combine(_root.FullName, "base.tmp"),
            MineFilePath = Path.Combine(_root.FullName, "mine.tmp")
        };
        File.WriteAllBytes(_request.BaseFilePath, [1]);
        File.WriteAllBytes(_request.MineFilePath, [2]);
    }

    private ExternalDiffSessionStore CreateStore(Func<string, long>? getSpace = null) =>
        new(Path.Combine(_root.FullName, "sessions"), getAvailableSpace: getSpace);

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData("image.PNG", DiffPerformanceOptions.MaximumBinaryFileBytes)]
    [InlineData("data.xlsb", DiffPerformanceOptions.MaximumBinaryFileBytes)]
    [InlineData("source.cs", DiffPerformanceOptions.MaximumTextFileBytes)]
    [InlineData("data.csv", DiffPerformanceOptions.MaximumTextFileBytes)]
    [InlineData("source.rtf", DiffPerformanceOptions.MaximumTextFileBytes)]
    [InlineData("custom.data", DiffPerformanceOptions.MaximumTextFileBytes)]
    public async Task OriginalFilenameDeterminesLimitBeforeEitherInputIsCopied(string name, long limit)
    {
        var store = CreateStore();
        using (var mine = File.OpenWrite(_request.MineFilePath)) mine.SetLength(limit + 1);
        await Assert.ThrowsAsync<ComparisonResourceLimitException>(() =>
            store.CreateAsync(_request with { OriginalFileName = name }, CancellationToken.None));
        Assert.False(Directory.Exists(store.RootPath));
    }

    [Fact]
    public async Task UnknownExtensionIsNotAssumedBinary()
    {
        var store = CreateStore();
        using (var file = File.OpenWrite(_request.BaseFilePath))
            file.SetLength(DiffPerformanceOptions.MaximumBinaryFileBytes + 1);
        var session = await store.CreateAsync(_request, CancellationToken.None);
        Assert.Equal(DiffPerformanceOptions.MaximumBinaryFileBytes + 1, session.BaseLength);
    }

    [Theory]
    [InlineData("book.XLSM")]
    [InlineData("notes.docx")]
    [InlineData("old.xls")]
    public async Task StructuredOfficeInputsDoNotInheritTheTextLimit(string name)
    {
        using (var file = File.OpenWrite(_request.BaseFilePath))
            file.SetLength(DiffPerformanceOptions.MaximumTextFileBytes + 1);
        var store = CreateStore(_ => 0);
        // Reaching the disk guard means the format preflight passed.
        await Assert.ThrowsAsync<IOException>(() =>
            store.CreateAsync(_request with { OriginalFileName = name }, CancellationToken.None));
        Assert.Empty(Directory.EnumerateDirectories(store.RootPath));
    }

    [Fact]
    public async Task PropertyPairCeilingIncludesBothSnapshotsAndAllowsTheExactLimit()
    {
        var store = CreateStore();
        var request = _request with { InvocationSource = ExternalDiffRequest.PropertySource };
        using (var file = File.OpenWrite(request.BaseFilePath))
            file.SetLength(DiffPerformanceOptions.MaximumPropertyPairBytes - 1);
        var session = await store.CreateAsync(request, CancellationToken.None);
        Assert.Equal(DiffPerformanceOptions.MaximumPropertyPairBytes, session.BaseLength + session.MineLength);
        File.WriteAllBytes(request.MineFilePath, [2, 3]);
        await Assert.ThrowsAsync<ComparisonResourceLimitException>(() =>
            store.CreateAsync(request, CancellationToken.None));
        Assert.Equal(session.SessionDirectoryPath, Assert.Single(Directory.EnumerateDirectories(store.RootPath)));
    }

    [Fact]
    public async Task GrowthDuringCopyCannotBypassCombinedLimit()
    {
        var request = _request with { InvocationSource = ExternalDiffRequest.PropertySource };
        using (var file = File.OpenWrite(request.MineFilePath))
            file.SetLength(DiffPerformanceOptions.MaximumPropertyPairBytes - 1);
        var checks = 0;
        var store = CreateStore(_ =>
        {
            if (++checks == 3)
            {
                using var append = new FileStream(request.MineFilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                append.WriteByte(3);
            }
            return long.MaxValue;
        });
        await Assert.ThrowsAsync<ComparisonResourceLimitException>(() => store.CreateAsync(request, CancellationToken.None));
        Assert.Empty(Directory.EnumerateDirectories(store.RootPath));
        Assert.Equal(DiffPerformanceOptions.MaximumPropertyPairBytes, new FileInfo(request.MineFilePath).Length);
    }

    [Fact]
    public async Task CapacityPreflightAccountsForBothFilesPlusReserve()
    {
        var checks = 0;
        var store = CreateStore(directory =>
        {
            Assert.Equal(Path.Combine(_root.FullName, "sessions"), Path.TrimEndingDirectorySeparator(directory));
            checks++;
            return DiffPerformanceOptions.SnapshotReservedFreeBytes + 1;
        });
        await Assert.ThrowsAsync<IOException>(() => store.CreateAsync(_request, CancellationToken.None));
        Assert.Equal(1, checks);
        Assert.Empty(Directory.EnumerateDirectories(store.RootPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterSpaceLossOrCancellationPreservesFrozenSessionOnRefresh(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var original = await CreateStore().CreateAsync(_request, CancellationToken.None);
        File.Delete(_request.BaseFilePath);
        File.WriteAllBytes(_request.MineFilePath, new byte[300_000]);
        var checks = 0;
        var store = CreateStore(_ =>
        {
            if (++checks < 4) return long.MaxValue;
            if (!cancel) return DiffPerformanceOptions.SnapshotReservedFreeBytes;
            cancellation.Cancel();
            return long.MaxValue;
        });
        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.RefreshMineAsync(original, cancellation.Token));
        else
            await Assert.ThrowsAsync<IOException>(() => store.RefreshMineAsync(original, cancellation.Token));
        Assert.Equal(original.SessionDirectoryPath, Assert.Single(Directory.EnumerateDirectories(store.RootPath)));
        Assert.Equal([1], File.ReadAllBytes(original.BaseSnapshotPath));
        Assert.Equal([2], File.ReadAllBytes(original.MineSnapshotPath));
        Assert.Equal(300_000, new FileInfo(_request.MineFilePath).Length);
    }
}
