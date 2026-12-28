using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Differ.App.Resources;
using Differ.App.Services;
using Differ.Core.External;

namespace Differ.App.Tests;

public sealed class SvnPropertyReaderTests
{
    private const string Target = @"D:\测试 - 样例\计划 (dev) - 新增.xlsx";
    private const string Left = Target + " - svn:mime-type : 工作基础版本";
    private const string Right = Target + " - svn:mime-type : 工作副本";

    [Theory]
    [InlineData(Left, Right, "svn:mime-type", "", "application/octet-stream")]
    [InlineData(Target + " - svn:needs-lock : Working Base", Target + " - svn:needs-lock : Working Copy", "svn:needs-lock", "", "*")]
    [InlineData(Target + " - dev:tag_a.1 : 工作基础版本", Target + " - dev:tag_a.1 : 工作副本", "dev:tag_a.1", "\t甲\r\n  ", "乙\n 🏷\n")]
    [InlineData(Target + " - 属性 svn:ignore : 基础版本", Target + " - 属性 svn:ignore : 工作版本", "svn:ignore", "a\nb", "")]
    [InlineData(Target + " - 属性 svn:ignore: 工作基础，版本 245", Target + " - 属性 svn:ignore : 工作版本", "svn:ignore", "a\nb", "")]
    [InlineData(Target + " - Property svn:needs-lock : Working Base, Revision 1", Target + " - Property svn:needs-lock : working copy", "svn:needs-lock", "*", "")]
    [InlineData(Target + " - Property svn:needs-lock : working base", Target + " - Property svn:needs-lock : working copy", "svn:needs-lock", "*", "")]
    public async Task ParsesBothLocalizedSidesAndPreservesSnapshotValues(
        string left, string right, string name, string oldValue, string newValue)
    {
        var change = await ReadPairAsync(left, right, Encoding.UTF8.GetBytes(oldValue), Encoding.UTF8.GetBytes(newValue));

        Assert.Equal(new SvnPropertyChange(Target, name, oldValue, newValue), change);
    }

    [Theory]
    [InlineData(Left, @"D:\其他\计划 (dev) - 新增.xlsx - svn:mime-type : 工作副本")]
    [InlineData(Left, Target + " - svn:MIME-type : 工作副本")]
    [InlineData(Left, Left)]
    [InlineData(Right, Left)]
    [InlineData(Left, Target + " - svn:mime-type : 远程文件")]
    [InlineData("属性 svn:mime-type: 版本 12", "属性 svn:mime-type: 版本 13")]
    [InlineData("新增.xlsx - svn:mime-type : 工作基础版本", "新增.xlsx - svn:mime-type : 工作副本")]
    [InlineData(@"...\新增.xlsx - svn:mime-type : 工作基础版本", @"...\新增.xlsx - svn:mime-type : 工作副本")]
    [InlineData(null, null)]
    public async Task AmbiguousAndHistoricalLabelsPreserveValuesWithoutAssigningTarget(string? left, string? right)
    {
        var change = await ReadPairAsync(left, right, [], [42]);

        Assert.Null(change.Target);
        Assert.Equal(right ?? SvnPropertyStrings.UnknownProperty, change.Name);
        Assert.Equal("*", change.MineValue);
        Assert.Null(change.Error);
    }

    [Fact]
    public void FullPathIdentityCannotBeReplacedWithTheFileName()
    {
        Assert.True(SvnPropertyReader.Matches(@"D:\Root\file.xlsx", @"d:\root\File.xlsx"));
        Assert.False(SvnPropertyReader.Matches(@"D:\Root\file.xlsx", @"D:\Other\file.xlsx"));
        Assert.False(SvnPropertyReader.Matches("file.xlsx", "file.xlsx"));
        Assert.False(SvnPropertyReader.Matches(null, Target));
    }

    [Fact]
    public void CompactedTitleMustEqualTortoiseProjectionOfTheFullPath()
    {
        var path = @"D:\first\second\" + new string('a', 90) + @"\table.xlsx";
        var compact = @"D:\first\second\" + new string('a', 49) + @"...\table.xlsx";

        Assert.True(SvnPropertyReader.Matches(compact, path));
        Assert.False(SvnPropertyReader.Matches(@"D:\first\...\table.xlsx", path));
        Assert.False(SvnPropertyReader.Matches(compact, path.Replace("first", "other", StringComparison.Ordinal)));
        Assert.False(SvnPropertyReader.Matches(compact, path + ".bak"));
    }

    [Theory]
    [InlineData(@"D:\first\second\")]
    [InlineData(@"\\server\share\")]
    public void LongPathsUseTortoiseDirectoryShorteningBeforeWindowsCompaction(string root)
    {
        var path = root + new string('a', 245) + @"\last\table.xlsx";
        Assert.True(SvnPropertyReader.Matches(root + @"...\last\table.xlsx", path));
        Assert.False(SvnPropertyReader.Matches(root + @"...\other\table.xlsx", path));
    }

    [Fact]
    public async Task PairBudgetIsMeasuredInBytesIncludingBothSnapshots()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('数', 349525));
        var atLimit = await ReadPairAsync(Left, Right, bytes, [42]);
        var tooLarge = await ReadPairAsync(Left, Right, bytes, [42, 42]);

        Assert.Null(atLimit.Error);
        Assert.Equal(349525, atLimit.BaseValue.Length);
        Assert.Equal(SvnPropertyStrings.PropertyTooLarge, tooLarge.Error);
        Assert.Empty(tooLarge.BaseValue);
        Assert.Empty(tooLarge.MineValue);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    public async Task BinaryOrInvalidUtf8IsReportedWithoutReplacementCharacters(int invalid)
    {
        var change = await ReadPairAsync(Left, Right, [checked((byte)invalid)], [42]);
        Assert.Equal(SvnPropertyStrings.PropertyEncodingError, change.Error);
        Assert.Empty(change.BaseValue);
    }

    [Fact]
    public async Task FailedSnapshotsDoNotFallBackToTheOriginalTemporaryFiles()
    {
        var change = await ReadPairAsync(Left, Right, [], [42], failed: true);
        Assert.Equal(SvnPropertyStrings.PropertyReadError, change.Error);
        Assert.Equal(Target, change.Target);
        Assert.Empty(change.MineValue);
    }

    [Fact]
    public async Task CancellationDoesNotBecomeAPropertyReadError()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ReadPairAsync(Left, Right, [], [42], cancellationToken: cancellation.Token));
    }

    private static async Task<SvnPropertyChange> ReadPairAsync(
        string? left, string? right, byte[] oldBytes, byte[] newBytes,
        bool failed = false, CancellationToken cancellationToken = default)
    {
        var directory = Directory.CreateTempSubdirectory("Differ-property-");
        var basePath = Path.Combine(directory.FullName, "base.tmp");
        var minePath = Path.Combine(directory.FullName, "mine.tmp");
        try
        {
            await File.WriteAllBytesAsync(basePath, oldBytes, CancellationToken.None);
            await File.WriteAllBytesAsync(minePath, newBytes, CancellationToken.None);
            var request = new ExternalDiffRequest
            {
                InvocationSource = "tortoisesvn-props",
                BaseFilePath = failed ? basePath : "unavailable-base.tmp",
                MineFilePath = failed ? minePath : "unavailable-mine.tmp",
                BaseDisplayName = left,
                MineDisplayName = right
            };
            var session = failed
                ? ExternalDiffSession.CreateFailed(request, "private diagnostic")
                : new ExternalDiffSession
                {
                    SessionId = Guid.NewGuid(),
                    Request = request,
                    BaseSnapshotPath = basePath,
                    MineSnapshotPath = minePath
                };
            return await SvnPropertyReader.ReadAsync(session, cancellationToken);
        }
        finally
        {
            File.Delete(basePath);
            File.Delete(minePath);
            directory.Delete();
        }
    }
}
