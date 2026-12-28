using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Differ.Core.External;

namespace Differ.App.Services;

// TortoiseSVN starts one process per changed property and then the content viewer.
// Snapshotting, CLR startup and pipe delivery can finish in a different order.
internal sealed class SvnPropertyInbox(Func<int, bool>? preparingContent = null)
{
    private static readonly TimeSpan MatchingWindow = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StandaloneDelay = TimeSpan.FromSeconds(3);
    private readonly List<Pending> _pending = [];
    private readonly List<Content> _contents = [];

    public bool IsIdle => _pending.Count == 0 && _contents.Count == 0;
    public bool HasPending => _pending.Count != 0;

    public static (int Launcher, DateTimeOffset Started) GetInvocation(ExternalDiffRequest request)
    {
        if (request.InvocationSource is not ("tortoisesvn" or ExternalDiffRequest.PropertySource))
            return default;

        using var process = Process.GetCurrentProcess();
        // Query only our own process. The parent is an isolation key, never a save authorization.
        var status = NtQueryInformationProcess(process.Handle, 0, out var info, Marshal.SizeOf<ProcessInfo>(), out _);
        return (status == 0 ? (int)info.ParentProcessId : 0, process.StartTime.ToUniversalTime());
    }

    // A named handle lives only while an invocation from this launcher is preparing
    // or forwarding a file. No paths or data are shared. A crash releases it too.
    private static string Marker(int launcher) =>
        $"Differ.Preparing.{AppRuntimeProfile.CreateDiffInstanceKey()}.{launcher}";

    public static EventWaitHandle? BeginContent(int launcher)
    {
        if (launcher <= 0) return null;
        try
        {
            return new EventWaitHandle(false, EventResetMode.ManualReset, Marker(launcher),
                new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true });
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return null;
        }
    }

    public static bool IsPreparing(int launcher)
    {
        if (launcher <= 0) return false;
        try
        {
            using var handle = EventWaitHandle.OpenExisting(Marker(launcher),
                new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = true });
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }

    public void AcceptProperty(ExternalDiffSession session, SvnPropertyChange change, DateTimeOffset now)
    {
        var input = new Pending(session.LauncherProcessId, session.InvokedUtc, change, now + StandaloneDelay);
        if (change.Target is not null)
        {
            // Keep the whole group together while additional properties are arriving.
            foreach (var other in _pending.Where(p => p.SameTarget(input)))
                other.Due = input.Due;
        }
        _pending.Add(input);
        Match(now);
    }

    public void AcceptContent(ExternalDiffSession session, Guid tab, DateTimeOffset now,
        Action<IReadOnlyList<SvnPropertyChange>> update)
    {
        if (session.Request.InvocationSource != "tortoisesvn"
            || session.Request.MineRevision is not ("WC" or "WORKING")
            || session.Request.BaseRevision is not ("BASE" or null or ""))
            return;

        var superseded = _contents.Any(c => c.Tab == tab && c.Started >= session.InvokedUtc);
        if (!superseded)
        {
            foreach (var old in _contents.Where(c => c.Tab == tab))
                old.Retire();
        }
        var content = new Content(tab, session.LauncherProcessId, session.InvokedUtc,
            session.Request.MineFilePath, now + MatchingWindow, superseded ? null : update);
        _contents.Add(content);
        // A repeated open can have identical file bytes but different or removed properties.
        if (!superseded) update([]);
        Match(now);
    }

    public void ClearContent() => _contents.Clear();

    public void Forget(Guid tab) => _contents.RemoveAll(c => c.Tab == tab);

    public IReadOnlyList<IReadOnlyList<SvnPropertyChange>> Expire(DateTimeOffset now)
    {
        if (_pending.Count > 0) Match(now);
        _contents.RemoveAll(c => c.Due <= now);
        var expired = _pending.Where(p => p.Due <= now).ToArray();
        _pending.RemoveAll(p => p.Due <= now);
        // Never coalesce unknown targets or discard two different values for the same key.
        return expired.GroupBy(p => (p.Parent, p.Change.Target, Unique: p.Change.Target is null ? p : null))
            .Select(g => (IReadOnlyList<SvnPropertyChange>)g.Select(p => p.Change).Distinct().ToArray())
            .ToArray();
    }

    private void Match(DateTimeOffset now)
    {
        var busy = new Dictionary<int, bool>();
        foreach (var input in _pending.ToArray())
        {
            if (input.Parent <= 0 || input.Change.Target is null) continue;
            if (preparingContent is not null)
            {
                if (!busy.TryGetValue(input.Parent, out var waiting))
                    busy[input.Parent] = waiting = preparingContent(input.Parent);
                if (waiting && now < input.Deadline)
                {
                    if (input.Due <= now) input.Due = now.AddMilliseconds(500);
                    continue;
                }
            }
            // The first subsequent file call is the end of this property batch.
            // Never send an older batch to a tab that has since been reopened.
            var content = _contents.Where(c => c.Parent == input.Parent
                    && c.Started >= input.Started && c.Started - input.Started <= MatchingWindow
                    && SvnPropertyReader.Matches(input.Change.Target, c.Path))
                .MinBy(c => c.Started);
            if (content is null) continue;
            if (content.Update is null)
            {
                _pending.Remove(input);
                continue;
            }
            _pending.Remove(input);
            if (content.Values.TryGetValue(input.Change.Name, out var current)
                && current.Started > input.Started) continue;
            content.Values[input.Change.Name] = input;
            content.Update(content.Values.Values.OrderBy(p => p.Change.Name, StringComparer.Ordinal)
                .Select(p => p.Change).ToArray());
        }
    }

    private sealed class Pending(int parent, DateTimeOffset started, SvnPropertyChange change, DateTimeOffset due)
    {
        public int Parent { get; } = parent;
        public DateTimeOffset Started { get; } = started;
        public SvnPropertyChange Change { get; } = change;
        public DateTimeOffset Deadline { get; } = due.AddMinutes(2);
        public DateTimeOffset Due { get; set; } = due;

        public bool SameTarget(Pending other) => Parent == other.Parent
            && string.Equals(Change.Target, other.Change.Target, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Content(Guid tab, int parent, DateTimeOffset started, string path,
        DateTimeOffset due, Action<IReadOnlyList<SvnPropertyChange>>? update)
    {
        public Guid Tab { get; } = tab;
        public int Parent { get; } = parent;
        public DateTimeOffset Started { get; } = started;
        public string Path { get; } = path;
        public DateTimeOffset Due { get; } = due;
        public Action<IReadOnlyList<SvnPropertyChange>>? Update { get; private set; } = update;
        public Dictionary<string, Pending> Values { get; } = new(StringComparer.Ordinal);

        public void Retire()
        {
            Update = null;
            Values.Clear();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint ExitStatus, Peb, Affinity, Priority, ProcessId, ParentProcessId;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryInformationProcess(nint processHandle, int infoClass,
        out ProcessInfo info, int size, out int returned);
}
