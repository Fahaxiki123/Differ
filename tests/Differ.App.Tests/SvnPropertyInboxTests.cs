using System.IO;
using Differ.App.Services;
using Differ.Core.External;

namespace Differ.App.Tests;

public sealed class SvnPropertyInboxTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private const string Sheet = @"D:\A\采购单.xlsx";
    private const string OtherSheet = @"D:\B\采购单.xlsx";
    private static readonly SvnPropertyChange Mime = new(Sheet, "svn:mime-type", "", "application/octet-stream");
    private static readonly SvnPropertyChange Locked = new(Sheet, "svn:needs-lock", "", "*");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ValuesAreCollectedByFileEvenIfThePipeDeliversTheFileFirst(bool fileFirst)
    {
        var inbox = new SvnPropertyInbox();
        IReadOnlyList<SvnPropertyChange> rows = [];
        var body = Request(300);
        void Open() => inbox.AcceptContent(body, body.SessionId, Now, value => rows = value);
        if (fileFirst) Open();
        inbox.AcceptProperty(Request(200), Locked, Now);
        inbox.AcceptProperty(Request(100), Mime, Now);
        inbox.AcceptProperty(Request(50), Locked with { MineValue = "old" }, Now);
        if (!fileFirst) Open();
        Assert.Equal([Mime, Locked], rows);
        Assert.Empty(inbox.Expire(Now.AddMinutes(1)));
        Assert.True(inbox.IsIdle);
    }

    [Fact]
    public void SameFileNameDifferentDirectoriesAndDifferentLaunchersStaySeparate()
    {
        var inbox = new SvnPropertyInbox();
        inbox.AcceptProperty(Request(1), Mime, Now);
        inbox.AcceptProperty(Request(2), Locked with { Target = OtherSheet }, Now);
        inbox.AcceptProperty(Request(3, parent: 13), Locked, Now);
        IReadOnlyList<SvnPropertyChange> left = [], right = [];
        inbox.AcceptContent(Request(10, OtherSheet), Guid.NewGuid(), Now, v => right = v);
        inbox.AcceptContent(Request(11), Guid.NewGuid(), Now, v => left = v);
        Assert.Equal(Mime, Assert.Single(left));
        Assert.Equal(OtherSheet, Assert.Single(right).Target);
        Assert.Equal(Locked, Assert.Single(Assert.Single(inbox.Expire(Now.AddSeconds(5)))));
    }

    [Fact]
    public void NewBatchReplacesPreviousPropertiesWhenTheSameTabIsReused()
    {
        var inbox = new SvnPropertyInbox();
        var tab = Guid.NewGuid();
        IReadOnlyList<SvnPropertyChange> rows = [];
        inbox.AcceptProperty(Request(1), Mime, Now);
        inbox.AcceptContent(Request(2), tab, Now, v => rows = v);
        inbox.AcceptProperty(Request(3), Locked, Now);
        Assert.Equal(Mime, Assert.Single(rows));
        inbox.AcceptContent(Request(4), tab, Now, v => rows = v);
        Assert.Equal(Locked, Assert.Single(rows));
        inbox.AcceptContent(Request(5), tab, Now, v => rows = v);
        Assert.Empty(rows);
        inbox.Forget(tab);
        Assert.True(inbox.IsIdle);
    }

    [Fact]
    public void MissingBodyShowsOneReadOnlyGroupAndNeverMatchesUnrelatedSessions()
    {
        var inbox = new SvnPropertyInbox();
        inbox.AcceptProperty(Request(1), Mime, Now);
        inbox.AcceptProperty(Request(2), Locked, Now);
        var rejected = Request(3);
        foreach (var request in new[]
        {
            rejected.Request with { InvocationSource = ExternalDiffRequest.LocalFileSource },
            rejected.Request with { BaseRevision = "123", MineRevision = "124" },
            rejected.Request with { InvocationSource = null }
        })
        {
            inbox.AcceptContent(rejected with { Request = request }, Guid.NewGuid(), Now,
                _ => Assert.Fail("Unrelated content received SVN properties."));
        }
        Assert.Empty(inbox.Expire(Now.AddMilliseconds(500)));
        Assert.Equal([Mime, Locked], Assert.Single(inbox.Expire(Now.AddSeconds(5))));
        Assert.True(inbox.IsIdle);
    }

    [Fact]
    public void UncertainTitleStaleRequestAndClosedTabAreNotSilentlyDropped()
    {
        var inbox = new SvnPropertyInbox();
        var tab = Guid.NewGuid();
        inbox.AcceptContent(Request(5), tab, Now, changes => Assert.Empty(changes));
        inbox.AcceptProperty(Request(2), Mime with { Target = null }, Now);
        inbox.AcceptProperty(Request(-60000), Locked, Now);
        inbox.Forget(tab);
        inbox.AcceptProperty(Request(3), Mime, Now);
        Assert.Equal(3, inbox.Expire(Now.AddMinutes(1)).Sum(group => group.Count));
        Assert.True(inbox.IsIdle);
    }

    [Fact]
    public async Task PropertySnapshotSurvivesForwardingAfterTemporaryFilesDisappear()
    {
        var folder = Directory.CreateTempSubdirectory("Differ-PropertyPipe-");
        try
        {
            var key = Guid.NewGuid().ToString("N");
            using var primary = new ExternalDiffInstanceCoordinator(key);
            using var sender = new ExternalDiffInstanceCoordinator(key);
            var store = new ExternalDiffSessionStore(Path.Combine(folder.FullName, "snapshots"));
            var left = Path.Combine(folder.FullName, "old.tmp");
            var right = Path.Combine(folder.FullName, "new.tmp");
            File.WriteAllBytes(left, []);
            File.WriteAllText(right, "*");
            var request = new ExternalDiffRequest
            {
                InvocationSource = ExternalDiffRequest.PropertySource,
                BaseFilePath = left,
                MineFilePath = right,
                BaseDisplayName = Sheet + " - svn:needs-lock : 工作基础版本",
                MineDisplayName = Sheet + " - svn:needs-lock : 工作副本"
            };
            var (parent, started) = SvnPropertyInbox.GetInvocation(request);
            var session = (await store.CreateAsync(request, CancellationToken.None)) with
            {
                LauncherProcessId = parent,
                InvokedUtc = started
            };
            File.Delete(left);
            File.Delete(right);
            Assert.True(session.LauncherProcessId > 0);
            var inbox = new SvnPropertyInbox();
            primary.StartListening(async (received, token) =>
            {
                var row = await SvnPropertyReader.ReadAsync(received, token);
                inbox.AcceptProperty(received, row, Now);
                Assert.True(store.TryDelete(received));
            });
            Assert.True(await sender.ForwardAsync(session, TimeSpan.FromSeconds(5), CancellationToken.None));
            IReadOnlyList<SvnPropertyChange> rows = [];
            inbox.AcceptContent(Request(3) with { LauncherProcessId = parent, InvokedUtc = started }, Guid.NewGuid(), Now, v => rows = v);
            Assert.Equal(Locked, Assert.Single(rows));
            Assert.Empty(Directory.EnumerateDirectories(store.RootPath));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void PreparationMarkerOutlivesTheFirstOfTwoCalls()
    {
        using (var first = SvnPropertyInbox.BeginContent(Environment.ProcessId))
        {
            Assert.NotNull(first);
            using (var second = SvnPropertyInbox.BeginContent(Environment.ProcessId))
            {
                Assert.NotNull(second);
                Assert.True(SvnPropertyInbox.IsPreparing(Environment.ProcessId));
            }
            Assert.True(SvnPropertyInbox.IsPreparing(Environment.ProcessId));
        }
        Assert.False(SvnPropertyInbox.IsPreparing(Environment.ProcessId));
    }

    [Fact]
    public void SlowSnapshotAndReorderedCompactedNamesArePairedInLaunchOrder()
    {
        var busy = true;
        var inbox = new SvnPropertyInbox(_ => busy);
        var left = @"D:\first\second\" + new string('a', 90) + @"\table.xlsx";
        var right = left.Replace(@"a\table", @"b\table", StringComparison.Ordinal);
        var compact = @"D:\first\second\" + new string('a', 49) + @"...\table.xlsx";
        var mime = Mime with { Target = compact };
        var needsLock = Locked with { Target = compact };
        inbox.AcceptProperty(Request(1), mime, Now);
        inbox.AcceptProperty(Request(3), needsLock, Now);
        IReadOnlyList<SvnPropertyChange> a = [], b = [];
        inbox.AcceptContent(Request(4, right), Guid.NewGuid(), Now, rows => b = rows);
        Assert.Empty(inbox.Expire(Now.AddSeconds(8)));
        Assert.Empty(b);
        inbox.AcceptContent(Request(2, left), Guid.NewGuid(), Now.AddSeconds(9), rows => a = rows);
        busy = false;
        Assert.Empty(inbox.Expire(Now.AddSeconds(10)));
        Assert.Equal(mime, Assert.Single(a));
        Assert.Equal(needsLock, Assert.Single(b));
    }

    [Fact]
    public void LateOlderChangeDoesNotContaminateReopenedFile()
    {
        var inbox = new SvnPropertyInbox();
        var tab = Guid.NewGuid();
        IReadOnlyList<SvnPropertyChange> rows = [];
        inbox.AcceptContent(Request(30), tab, Now, v => rows = v);
        inbox.AcceptContent(Request(10), tab, Now, v => rows = v);
        inbox.AcceptProperty(Request(20), Mime, Now);
        inbox.AcceptProperty(Request(5), Locked, Now);
        Assert.Equal(Mime, Assert.Single(rows));
    }

    private static ExternalDiffSession Request(int milliseconds, string path = Sheet, int parent = 12) => new()
    {
        SessionId = Guid.NewGuid(),
        Request = new ExternalDiffRequest
        {
            BaseFilePath = "base.tmp",
            MineFilePath = path,
            InvocationSource = "tortoisesvn",
            BaseRevision = "BASE",
            MineRevision = "WC"
        },
        BaseSnapshotPath = "old.tmp",
        MineSnapshotPath = "new.tmp",
        LauncherProcessId = parent,
        InvokedUtc = Now.AddMilliseconds(milliseconds)
    };
}
