using System.Buffers;
using System.Globalization;

namespace Differ.Core.Algorithms;

public sealed record InlineDiffSegment(string Text, bool IsChanged);

public sealed record InlineDiffResult(
    IReadOnlyList<InlineDiffSegment> OldSegments,
    IReadOnlyList<InlineDiffSegment> NewSegments)
{
    public bool IsApproximate { get; init; }
}

public static class InlineTextDiffer
{
    private const int MaximumMyersDepth = 512;

    private readonly record struct ComparisonToken(
        int OriginalStart,
        int OriginalLength,
        bool IsCanonicalSpace);

    public static InlineDiffResult Compare(string? oldText, string? newText)
    {
        return Compare(oldText, newText, WhitespaceComparisonMode.Exact, ignoreCase: false);
    }

    public static InlineDiffResult Compare(
        string? oldText,
        string? newText,
        bool ignoreWhitespace,
        bool ignoreCase)
    {
        return Compare(
            oldText,
            newText,
            ignoreWhitespace ? WhitespaceComparisonMode.IgnoreAll : WhitespaceComparisonMode.Exact,
            ignoreCase);
    }

    public static InlineDiffResult Compare(
        string? oldText,
        string? newText,
        WhitespaceComparisonMode whitespaceMode,
        bool ignoreCase = false)
    {
        var left = oldText ?? string.Empty;
        var right = newText ?? string.Empty;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (left.Length == 0 || right.Length == 0)
        {
            if (whitespaceMode == WhitespaceComparisonMode.Exact)
            {
                return new InlineDiffResult(
                    left.Length == 0 ? [] : [new InlineDiffSegment(left, true)],
                    right.Length == 0 ? [] : [new InlineDiffSegment(right, true)]);
            }

            var leftHasContent = !SemanticTextNormalizer.IsBlank(left);
            var rightHasContent = !SemanticTextNormalizer.IsBlank(right);
            return new InlineDiffResult(
                left.Length == 0 ? [] : [new InlineDiffSegment(left, leftHasContent)],
                right.Length == 0 ? [] : [new InlineDiffSegment(right, rightHasContent)]);
        }

        if (string.Equals(left, right, comparison))
        {
            return new InlineDiffResult(
                [new InlineDiffSegment(left, false)],
                [new InlineDiffSegment(right, false)]);
        }

        var oldTokens = Tokenize(left, whitespaceMode);
        var newTokens = Tokenize(right, whitespaceMode);

        if (oldTokens.Count == 0 || newTokens.Count == 0)
        {
            return new InlineDiffResult(
                BuildTextFromTokenFlags(left, oldTokens, oldTokens.Count == 0 ? null : CreateAllTrue(oldTokens.Count)),
                BuildTextFromTokenFlags(right, newTokens, newTokens.Count == 0 ? null : CreateAllTrue(newTokens.Count)));
        }

        var oldChanged = new bool[oldTokens.Count];
        var newChanged = new bool[newTokens.Count];
        var approximate = DiffTokens(
            left,
            right,
            oldTokens,
            newTokens,
            oldChanged,
            newChanged,
            comparison);

        return new InlineDiffResult(
            BuildTextFromTokenFlags(left, oldTokens, oldChanged),
            BuildTextFromTokenFlags(right, newTokens, newChanged))
        {
            IsApproximate = approximate
        };
    }

    /// <summary>
    /// Compares formatted hex lines whose bytes are rendered as "XX " groups.
    /// Tokens are whole bytes, so segment boundaries never split a byte and
    /// only full bytes get highlighted.
    /// </summary>
    public static InlineDiffResult CompareHex(string? oldHex, string? newHex)
    {
        var left = oldHex ?? string.Empty;
        var right = newHex ?? string.Empty;
        if (left.Length == 0 || right.Length == 0)
        {
            return new InlineDiffResult(
                left.Length == 0 ? [] : [new InlineDiffSegment(left, true)],
                right.Length == 0 ? [] : [new InlineDiffSegment(right, true)]);
        }

        var oldTokens = SplitHexTokens(left);
        var newTokens = SplitHexTokens(right);
        var oldChanged = new bool[oldTokens.Count];
        var newChanged = new bool[newTokens.Count];
        DiffTokens(left, right, oldTokens, newTokens, oldChanged, newChanged, StringComparison.Ordinal);

        return new InlineDiffResult(
            BuildTextFromTokenFlags(left, oldTokens, oldChanged),
            BuildTextFromTokenFlags(right, newTokens, newChanged));
    }

    private static List<ComparisonToken> SplitHexTokens(string hex)
    {
        var tokens = new List<ComparisonToken>((hex.Length + 2) / 3);
        for (var index = 0; index < hex.Length; index += 3)
        {
            tokens.Add(new ComparisonToken(index, Math.Min(3, hex.Length - index), IsCanonicalSpace: false));
        }

        return tokens;
    }

    private static List<ComparisonToken> Tokenize(string value, WhitespaceComparisonMode mode)
    {
        if (mode == WhitespaceComparisonMode.Exact)
        {
            var exact = new List<ComparisonToken>(value.Length);
            var offset = 0;
            while (offset < value.Length)
            {
                var length = NextGraphemeLength(value, offset);
                exact.Add(new ComparisonToken(offset, length, IsCanonicalSpace: false));
                offset += length;
            }

            return exact;
        }

        if (mode == WhitespaceComparisonMode.IgnoreAll)
        {
            var filtered = new List<ComparisonToken>(value.Length);
            var offset = 0;
            while (offset < value.Length)
            {
                var length = NextGraphemeLength(value, offset);
                if (!IsWhitespaceOrIgnorableSlice(value, offset, length))
                {
                    filtered.Add(new ComparisonToken(offset, length, IsCanonicalSpace: false));
                }

                offset += length;
            }

            return filtered;
        }

        var semantic = new List<ComparisonToken>(value.Length);
        var position = 0;
        var pendingSpaceStart = -1;
        var pendingSpaceEnd = -1;
        var lastVisibleChar = '\0';
        var hasVisible = false;

        while (position < value.Length)
        {
            var length = NextGraphemeLength(value, position);
            if (IsIgnorableSlice(value, position, length))
            {
                position += length;
                continue;
            }

            if (IsWhitespaceSlice(value, position, length))
            {
                if (hasVisible)
                {
                    if (pendingSpaceStart < 0)
                    {
                        pendingSpaceStart = position;
                    }

                    pendingSpaceEnd = position + length;
                }

                position += length;
                continue;
            }

            var firstChar = value[position];
            if (pendingSpaceStart >= 0)
            {
                if (length == 1
                    && SemanticTextNormalizer.IsWordJoiningChar(lastVisibleChar)
                    && SemanticTextNormalizer.IsWordJoiningChar(firstChar))
                {
                    semantic.Add(new ComparisonToken(
                        pendingSpaceStart,
                        pendingSpaceEnd - pendingSpaceStart,
                        IsCanonicalSpace: true));
                }

                pendingSpaceStart = -1;
                pendingSpaceEnd = -1;
            }

            semantic.Add(new ComparisonToken(position, length, IsCanonicalSpace: false));
            lastVisibleChar = length == 1 ? firstChar : '\0';
            hasVisible = true;
            position += length;
        }

        return semantic;
    }

    private static int NextGraphemeLength(string value, int offset)
    {
        var ch = value[offset];
        if (ch < 0x80)
        {
            if (ch == '\r' && offset + 1 < value.Length && value[offset + 1] == '\n')
            {
                return 2;
            }

            if (offset + 1 >= value.Length || value[offset + 1] < 0x80)
            {
                return 1;
            }
        }

        return StringInfo.GetNextTextElementLength(value.AsSpan(offset));
    }

    private static bool IsIgnorableSlice(string value, int start, int length)
    {
        for (var index = 0; index < length; index++)
        {
            if (!SemanticTextNormalizer.IsIgnorableFormattingChar(value[start + index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsWhitespaceSlice(string value, int start, int length)
    {
        for (var index = 0; index < length; index++)
        {
            if (!SemanticTextNormalizer.IsLayoutWhitespace(value[start + index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsWhitespaceOrIgnorableSlice(string value, int start, int length)
    {
        for (var index = 0; index < length; index++)
        {
            var ch = value[start + index];
            if (!SemanticTextNormalizer.IsLayoutWhitespace(ch)
                && !SemanticTextNormalizer.IsIgnorableFormattingChar(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static bool DiffTokens(
        string left,
        string right,
        List<ComparisonToken> oldTokens,
        List<ComparisonToken> newTokens,
        bool[] oldChanged,
        bool[] newChanged,
        StringComparison comparison)
    {
        var budget = DiffPerformanceOptions.MaximumInlineAnchorComparisons;
        var approximate = false;
        CompareRange(0, oldTokens.Count, 0, newTokens.Count, 0);
        return approximate;

        void CompareRange(int oldStart, int oldCount, int newStart, int newCount, int depth)
        {
            var prefix = 0;
            while (prefix < oldCount
                && prefix < newCount
                && TokensEqual(left, oldTokens[oldStart + prefix], right, newTokens[newStart + prefix], comparison))
            {
                prefix++;
            }

            oldStart += prefix;
            newStart += prefix;
            oldCount -= prefix;
            newCount -= prefix;

            var suffix = 0;
            while (suffix < oldCount
                && suffix < newCount
                && TokensEqual(
                    left,
                    oldTokens[oldStart + oldCount - suffix - 1],
                    right,
                    newTokens[newStart + newCount - suffix - 1],
                    comparison))
            {
                suffix++;
            }

            oldCount -= suffix;
            newCount -= suffix;

            if (oldCount == 0 || newCount == 0)
            {
                MarkChanged(oldChanged, oldStart, oldCount);
                MarkChanged(newChanged, newStart, newCount);
                return;
            }

            // Fast exact Myers O((M+N)*D) path handles small-to-medium edit
            // distances even on very long paragraphs in linear-like time.
            var myersLimit = Math.Min(oldCount + newCount, MaximumMyersDepth);
            if (TryMyersDiff(left, right, oldTokens, newTokens, oldStart, oldCount, newStart, newCount,
                    oldChanged, newChanged, comparison, myersLimit))
            {
                return;
            }

            if ((long)(oldCount + 1) * (newCount + 1) <= DiffPerformanceOptions.MaximumInlineMatrixCells)
            {
                CompareWithLcs(left, right, oldTokens, newTokens, oldStart, oldCount, newStart, newCount,
                    oldChanged, newChanged, comparison);
                return;
            }

            if (depth < 16 && FindAnchor(oldStart, oldCount, newStart, newCount) is { } anchor)
            {
                CompareRange(oldStart, anchor.Old - oldStart, newStart, anchor.New - newStart, depth + 1);
                CompareRange(
                    anchor.Old + anchor.Length,
                    oldStart + oldCount - anchor.Old - anchor.Length,
                    anchor.New + anchor.Length,
                    newStart + newCount - anchor.New - anchor.Length,
                    depth + 1);
                return;
            }

            approximate = true;
            MarkChanged(oldChanged, oldStart, oldCount);
            MarkChanged(newChanged, newStart, newCount);
        }

        (int Old, int New, int Length)? FindAnchor(int oldStart, int oldCount, int newStart, int newCount)
        {
            const int width = 16;
            if (Math.Min(oldCount, newCount) < width || budget <= 0)
            {
                return null;
            }

            var anchors = new Dictionary<int, int>();
            var stride = Math.Max(width, newCount / 4096);
            for (var offset = 0; offset <= newCount - width; offset += stride)
            {
                anchors.TryAdd(HashWindow(right, newTokens, newStart + offset, width, comparison), newStart + offset);
            }

            for (var oldIndex = oldStart; oldIndex <= oldStart + oldCount - width && budget > 0; oldIndex++)
            {
                budget--;
                if (!anchors.TryGetValue(HashWindow(left, oldTokens, oldIndex, width, comparison), out var newIndex))
                {
                    continue;
                }

                var equal = true;
                for (var index = 0; index < width; index++)
                {
                    if (!TokensEqual(left, oldTokens[oldIndex + index], right, newTokens[newIndex + index], comparison))
                    {
                        equal = false;
                        break;
                    }
                }

                if (!equal)
                {
                    continue;
                }

                var startOld = oldIndex;
                var startNew = newIndex;
                while (startOld > oldStart
                    && startNew > newStart
                    && TokensEqual(left, oldTokens[startOld - 1], right, newTokens[startNew - 1], comparison))
                {
                    startOld--;
                    startNew--;
                }

                var length = oldIndex - startOld + width;
                while (startOld + length < oldStart + oldCount
                    && startNew + length < newStart + newCount
                    && TokensEqual(left, oldTokens[startOld + length], right, newTokens[startNew + length], comparison))
                {
                    length++;
                }

                return (startOld, startNew, length);
            }

            return null;
        }
    }

    private static bool TryMyersDiff(
        string left,
        string right,
        List<ComparisonToken> oldTokens,
        List<ComparisonToken> newTokens,
        int oldStart,
        int oldCount,
        int newStart,
        int newCount,
        bool[] oldChanged,
        bool[] newChanged,
        StringComparison comparison,
        int maxDepth)
    {
        var offset = maxDepth;
        var vLength = (2 * maxDepth) + 1;
        var v = ArrayPool<int>.Shared.Rent(vLength);
        var trace = ArrayPool<int>.Shared.Rent((maxDepth + 1) * (maxDepth + 1));
        try
        {
            v[offset + 1] = 0;
            for (var d = 0; d <= maxDepth; d++)
            {
                var traceBase = d * d;
                for (var k = -d; k <= d; k += 2)
                {
                    int x;
                    if (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]))
                    {
                        x = v[offset + k + 1];
                    }
                    else
                    {
                        x = v[offset + k - 1] + 1;
                    }

                    var y = x - k;
                    while (x < oldCount
                        && y < newCount
                        && TokensEqual(left, oldTokens[oldStart + x], right, newTokens[newStart + y], comparison))
                    {
                        x++;
                        y++;
                    }

                    v[offset + k] = x;
                    trace[traceBase + k + d] = x;

                    if (x == oldCount && y == newCount)
                    {
                        BacktrackMyers(trace, d, oldStart, oldCount, newStart, newCount, oldChanged, newChanged);
                        return true;
                    }
                }
            }

            return false;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(v);
            ArrayPool<int>.Shared.Return(trace);
        }
    }

    private static void BacktrackMyers(
        int[] trace,
        int finalDepth,
        int oldStart,
        int oldCount,
        int newStart,
        int newCount,
        bool[] oldChanged,
        bool[] newChanged)
    {
        var x = oldCount;
        var y = newCount;
        for (var d = finalDepth; d > 0; d--)
        {
            var prevDepth = d - 1;
            var prevBase = prevDepth * prevDepth;
            var k = x - y;
            int prevK;
            if (k == -d || (k != d && trace[prevBase + (k - 1) + prevDepth] < trace[prevBase + (k + 1) + prevDepth]))
            {
                prevK = k + 1;
            }
            else
            {
                prevK = k - 1;
            }

            var prevX = trace[prevBase + prevK + prevDepth];
            var prevY = prevX - prevK;

            if (prevK == k + 1)
            {
                // Insertion in newTokens at prevY
                newChanged[newStart + prevY] = true;
            }
            else
            {
                // Deletion from oldTokens at prevX
                oldChanged[oldStart + prevX] = true;
            }

            x = prevX;
            y = prevY;
        }
    }

    private static void CompareWithLcs(
        string left,
        string right,
        List<ComparisonToken> oldTokens,
        List<ComparisonToken> newTokens,
        int oldStart,
        int oldCount,
        int newStart,
        int newCount,
        bool[] oldChanged,
        bool[] newChanged,
        StringComparison comparison)
    {
        var stride = newCount + 1;
        var tableSize = (oldCount + 1) * stride;
        var table = ArrayPool<int>.Shared.Rent(tableSize);
        try
        {
            Array.Clear(table, 0, tableSize);
            for (var oldIndex = oldCount - 1; oldIndex >= 0; oldIndex--)
            {
                var rowOffset = oldIndex * stride;
                var nextRowOffset = rowOffset + stride;
                var oldToken = oldTokens[oldStart + oldIndex];
                for (var newIndex = newCount - 1; newIndex >= 0; newIndex--)
                {
                    table[rowOffset + newIndex] = TokensEqual(
                        left, oldToken, right, newTokens[newStart + newIndex], comparison)
                        ? table[nextRowOffset + newIndex + 1] + 1
                        : Math.Max(table[nextRowOffset + newIndex], table[rowOffset + newIndex + 1]);
                }
            }

            var oldPosition = 0;
            var newPosition = 0;
            while (oldPosition < oldCount && newPosition < newCount)
            {
                if (TokensEqual(
                    left, oldTokens[oldStart + oldPosition], right, newTokens[newStart + newPosition], comparison))
                {
                    oldPosition++;
                    newPosition++;
                }
                else if (table[((oldPosition + 1) * stride) + newPosition]
                    >= table[(oldPosition * stride) + newPosition + 1])
                {
                    oldChanged[oldStart + oldPosition] = true;
                    oldPosition++;
                }
                else
                {
                    newChanged[newStart + newPosition] = true;
                    newPosition++;
                }
            }

            MarkChanged(oldChanged, oldStart + oldPosition, oldCount - oldPosition);
            MarkChanged(newChanged, newStart + newPosition, newCount - newPosition);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(table);
        }
    }

    private static bool TokensEqual(
        string left,
        ComparisonToken leftToken,
        string right,
        ComparisonToken rightToken,
        StringComparison comparison)
    {
        if (leftToken.IsCanonicalSpace || rightToken.IsCanonicalSpace)
        {
            return leftToken.IsCanonicalSpace && rightToken.IsCanonicalSpace;
        }

        return left.AsSpan(leftToken.OriginalStart, leftToken.OriginalLength)
            .Equals(right.AsSpan(rightToken.OriginalStart, rightToken.OriginalLength), comparison);
    }

    private static int HashWindow(
        string text,
        List<ComparisonToken> tokens,
        int start,
        int width,
        StringComparison comparison)
    {
        var hash = 17;
        for (var index = 0; index < width; index++)
        {
            var token = tokens[start + index];
            var tokenHash = token.IsCanonicalSpace
                ? 0x20_5A5A
                : string.GetHashCode(text.AsSpan(token.OriginalStart, token.OriginalLength), comparison);
            hash = unchecked((hash * 31) + tokenHash);
        }

        return hash;
    }

    private static void MarkChanged(bool[] flags, int start, int count)
    {
        if (count > 0)
        {
            Array.Fill(flags, true, start, count);
        }
    }

    private static bool[] CreateAllTrue(int count)
    {
        var flags = new bool[count];
        Array.Fill(flags, true);
        return flags;
    }

    private static List<InlineDiffSegment> BuildTextFromTokenFlags(
        string text,
        List<ComparisonToken> tokens,
        bool[]? changedFlags)
    {
        if (text.Length == 0)
        {
            return [];
        }

        if (changedFlags is null || tokens.Count == 0)
        {
            return [new InlineDiffSegment(text, false)];
        }

        var hasAnyChange = false;
        for (var index = 0; index < changedFlags.Length; index++)
        {
            if (changedFlags[index])
            {
                hasAnyChange = true;
                break;
            }
        }

        if (!hasAnyChange)
        {
            return [new InlineDiffSegment(text, false)];
        }

        var segments = new List<InlineDiffSegment>(8);
        var cursor = 0;
        var runStart = 0;
        var runChanged = false;
        var hasRun = false;

        void EmitSlice(int sliceStart, int sliceLength, bool isChanged)
        {
            if (sliceLength <= 0)
            {
                return;
            }

            if (!hasRun)
            {
                runStart = sliceStart;
                runChanged = isChanged;
                hasRun = true;
                return;
            }

            if (runChanged == isChanged)
            {
                return;
            }

            segments.Add(new InlineDiffSegment(text.Substring(runStart, sliceStart - runStart), runChanged));
            runStart = sliceStart;
            runChanged = isChanged;
        }

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.OriginalStart > cursor)
            {
                EmitSlice(cursor, token.OriginalStart - cursor, isChanged: false);
            }

            EmitSlice(token.OriginalStart, token.OriginalLength, changedFlags[index]);
            cursor = token.OriginalStart + token.OriginalLength;
        }

        if (cursor < text.Length)
        {
            EmitSlice(cursor, text.Length - cursor, isChanged: false);
        }

        if (hasRun && text.Length > runStart)
        {
            segments.Add(new InlineDiffSegment(text[runStart..], runChanged));
        }

        return segments;
    }
}
