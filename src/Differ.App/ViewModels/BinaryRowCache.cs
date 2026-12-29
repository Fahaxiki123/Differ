using Differ.Core.Algorithms;
using Differ.Core.Models;
using Differ.Formats.Binary;

namespace Differ.App.ViewModels;

// Both panes and their overview share one bounded cache. A whole-file search
// may read every row, but cannot permanently retain every string or inline diff.
internal sealed class BinaryRowCache(DeferredBinaryNodeList source)
{
    private readonly Entry?[] _entries = new Entry?[DiffPerformanceOptions.BinaryRenderedRowCacheSize];

    internal sealed class Entry(int index, DiffKind kind, string oldText, string newText)
    {
        private InlineDiffResult? _inline;
        public int Index => index;
        public string OldText => oldText;
        public string NewText => newText;
        public InlineDiffResult Inline => LazyInitializer.EnsureInitialized(ref _inline, BuildInline);

        private InlineDiffResult BuildInline() =>
            ComparisonPresentationBuilder.BuildInlineDiff(kind, OldText, NewText, hexMode: true);
    }

    public int GetTextLength(int index) => source.GetTextLength(index);

    public Entry Get(int index)
    {
        ref var slot = ref _entries[index % _entries.Length];
        var cached = Volatile.Read(ref slot);
        if (cached?.Index == index) return cached;
        var text = source.GetText(index);
        var entry = new Entry(index, source.GetLine(index).Kind, text.OldText ?? string.Empty, text.NewText ?? string.Empty);
        Volatile.Write(ref slot, entry);
        return entry;
    }
}
