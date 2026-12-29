using System.Collections;
using System.Globalization;
using System.Text;
using Differ.Core.Algorithms;
using Differ.Core.Models;
using Differ.Formats.Binary.Resources;

namespace Differ.Formats.Binary;

/// <summary>Retain byte offsets and kinds. Hex strings are only needed for viewed or exported rows.</summary>
public sealed class DeferredBinaryNodeList : IReadOnlyList<DiffNode>
{
    private const int Width = DiffPerformanceOptions.HexLineBytes;
    private static readonly CompositeFormat ByteRowFormat = CompositeFormat.Parse(BinaryStrings.ByteRowFormat);
    private readonly byte[] _old;
    private readonly byte[] _new;
    private readonly List<Line> _lines;

    private DeferredBinaryNodeList(byte[] oldBytes, byte[] newBytes, List<Line> lines, DiffSummary summary)
    {
        _old = oldBytes;
        _new = newBytes;
        _lines = lines;
        Summary = summary;
    }

    public readonly record struct Line(int? OldOffset, int? NewOffset, DiffKind Kind)
    {
        public string StableId => $"bin:{Index(OldOffset)}:{Index(NewOffset)}";

        public string Path => string.Format(CultureInfo.InvariantCulture, ByteRowFormat, NewOffset ?? OldOffset);

        private static string Index(int? offset) => (offset / Width)?.ToString(CultureInfo.InvariantCulture) ?? "-";
    }

    public int Count => _lines.Count;

    public DiffSummary Summary { get; }

    public Line GetLine(int index) => _lines[index];

    public int GetTextLength(int index)
    {
        var line = _lines[index];
        var left = line.OldOffset is { } oldOffset ? Math.Min(Width, _old.Length - oldOffset) : 0;
        var right = line.NewOffset is { } newOffset ? Math.Min(Width, _new.Length - newOffset) : 0;
        return Math.Max(left, right) * 3 - 1;
    }

    public (string? OldText, string? NewText) GetText(int index)
    {
        var line = _lines[index];
        var left = Format(_old, line.OldOffset);
        return (left, line.Kind == DiffKind.Unchanged ? left : Format(_new, line.NewOffset));
    }

    public DiffNode this[int index]
    {
        get
        {
            var line = _lines[index];
            var text = GetText(index);
            return new DiffNode
            {
                StableId = line.StableId,
                Path = line.Path,
                Kind = line.Kind,
                OldIndex = line.OldOffset,
                NewIndex = line.NewOffset,
                OldValue = text.OldText,
                NewValue = text.NewText
            };
        }
    }

    public IEnumerator<DiffNode> GetEnumerator()
    {
        for (var i = 0; i < Count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal static DeferredBinaryNodeList Create(byte[] oldBytes, byte[] newBytes,
        bool includeUnchanged, CancellationToken cancellationToken)
    {
        var left = (oldBytes.Length + Width - 1) / Width;
        var right = (newBytes.Length + Width - 1) / Width;
        var common = Math.Min(left, right);
        var prefix = 0;
        var suffix = 0;
        // Trim edges in the original buffers. A one-byte edit near the 8 MiB
        // limit must not allocate a million alignment keys or match objects.
        while (prefix < common && SameLine(prefix, prefix)) prefix++;
        while (suffix < common - prefix && SameLine(left - suffix - 1, right - suffix - 1)) suffix++;

        var oldMiddle = left - prefix - suffix;
        var newMiddle = right - prefix - suffix;
        var lines = new List<Line>(includeUnchanged ? Math.Max(left, right) : 0);
        var counts = new int[Enum.GetValues<DiffKind>().Length];
        if (includeUnchanged)
            for (var i = 0; i < prefix; i++) Add(DiffKind.Unchanged, i, i);

        if (oldMiddle == 0 || newMiddle == 0)
        {
            for (var i = 0; i < oldMiddle; i++) Add(DiffKind.Deleted, prefix + i, null);
            for (var i = 0; i < newMiddle; i++) Add(DiffKind.Added, null, prefix + i);
        }
        else
        {
            // Latin-1 gives an exact ordinal key for all byte values, including
            // NUL and partial last lines. There is no source text decoding.
            var matches = SequenceAligner.Align(
                Slice(oldBytes, oldMiddle),
                Slice(newBytes, newMiddle),
                static bytes => Encoding.Latin1.GetString(bytes.Span),
                cancellationToken: cancellationToken);
            foreach (var match in matches)
            {
                var kind = match.Kind switch
                {
                    SequenceMatchKind.Equal => DiffKind.Unchanged,
                    SequenceMatchKind.Added => DiffKind.Added,
                    SequenceMatchKind.Deleted => DiffKind.Deleted,
                    SequenceMatchKind.Modified => DiffKind.Modified,
                    _ => throw new InvalidOperationException()
                };
                Add(kind, prefix + match.OldIndex, prefix + match.NewIndex);
            }
        }

        if (includeUnchanged)
            for (var i = 0; i < suffix; i++) Add(DiffKind.Unchanged, left - suffix + i, right - suffix + i);

        cancellationToken.ThrowIfCancellationRequested();
        var summary = new DiffSummary(counts[(int)DiffKind.Added], counts[(int)DiffKind.Deleted],
            counts[(int)DiffKind.Modified], 0, 0, 0, counts[(int)DiffKind.Unchanged]);
        return new DeferredBinaryNodeList(oldBytes, newBytes, lines, summary);

        bool SameLine(int oldLine, int newLine)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return SliceLine(oldBytes, oldLine).Span.SequenceEqual(SliceLine(newBytes, newLine).Span);
        }

        ReadOnlyMemory<byte>[] Slice(byte[] data, int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = new ReadOnlyMemory<byte>[count];
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result[i] = SliceLine(data, prefix + i);
            }
            return result;
        }

        void Add(DiffKind kind, int? oldLine, int? newLine)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (kind == DiffKind.Unchanged && !includeUnchanged) return;
            lines.Add(new Line(oldLine * Width, newLine * Width, kind));
            counts[(int)kind]++;
        }
    }

    private static ReadOnlyMemory<byte> SliceLine(byte[] bytes, int line)
    {
        var offset = line * Width;
        return bytes.AsMemory(offset, Math.Min(Width, bytes.Length - offset));
    }

    private static string? Format(byte[] data, int? offset)
    {
        if (offset is not { } start) return null;
        var bytes = data.AsMemory(start, Math.Min(Width, data.Length - start));
        return string.Create(bytes.Length * 3 - 1, bytes, static (output, input) =>
        {
            const string hex = "0123456789ABCDEF";
            var index = 0;
            foreach (var value in input.Span)
            {
                if (index != 0) output[index++] = ' ';
                output[index++] = hex[value >> 4];
                output[index++] = hex[value & 15];
            }
        });
    }
}
