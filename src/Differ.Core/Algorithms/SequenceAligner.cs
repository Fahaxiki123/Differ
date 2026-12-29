namespace Differ.Core.Algorithms;

public enum SequenceMatchKind
{
    Equal,
    Added,
    Deleted,
    Modified
}

public sealed record SequenceMatch<T>(
    SequenceMatchKind Kind,
    T? OldItem,
    T? NewItem,
    int? OldIndex,
    int? NewIndex);

public static class SequenceAligner
{
    // A quadratic LCS matrix is useful for small edits, but becomes both slow
    // and memory hungry for real-world workbooks and long documents. Large
    // inputs use the linear-space anchor path below after common edges are removed.
    public static IReadOnlyList<SequenceMatch<T>> Align<T>(
        IReadOnlyList<T> oldItems,
        IReadOnlyList<T> newItems,
        Func<T, string> keySelector,
        Func<T, T, double>? similarity = null,
        double replacementThreshold = 0.2,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(oldItems);
        ArgumentNullException.ThrowIfNull(newItems);
        ArgumentNullException.ThrowIfNull(keySelector);

        // Materialize keys once. The previous implementation called the key
        // selector inside every LCS matrix comparison; for Word this meant
        // normalizing the same paragraph thousands of times.
        var oldKeys = Keys(oldItems);
        var newKeys = Keys(newItems);
        var raw = BuildRawMatches(oldItems, newItems, oldKeys, newKeys, cancellationToken);
        return PairReplacements(raw, oldKeys, newKeys, similarity, replacementThreshold, cancellationToken);

        string[] Keys(IReadOnlyList<T> items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var keys = new string[items.Count];
            for (var index = 0; index < keys.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                keys[index] = keySelector(items[index]);
            }
            return keys;
        }
    }

    /// <summary>
    /// Marks a longest strictly increasing subsequence in source order.
    /// Entries outside it cannot be retained without crossing a matched pair.
    /// </summary>
    public static bool[] LongestIncreasingSubsequenceMask(
        IReadOnlyList<int> values,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        cancellationToken.ThrowIfCancellationRequested();
        var tails = new int[values.Count];
        var previous = new int[values.Count];
        var length = 0;
        for (var index = 0; index < values.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var low = 0;
            var high = length;
            while (low < high)
            {
                var middle = low + (high - low) / 2;
                if (values[tails[middle]] < values[index]) low = middle + 1;
                else high = middle;
            }

            previous[index] = low == 0 ? -1 : tails[low - 1];
            tails[low] = index;
            if (low == length) length++;
        }

        var selected = new bool[values.Count];
        for (var index = length == 0 ? -1 : tails[length - 1]; index >= 0; index = previous[index])
        {
            cancellationToken.ThrowIfCancellationRequested();
            selected[index] = true;
        }
        return selected;
    }

    private static List<SequenceMatch<T>> BuildRawMatches<T>(
        IReadOnlyList<T> oldItems,
        IReadOnlyList<T> newItems,
        string[] oldKeys,
        string[] newKeys,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var prefixLength = 0;
        while (prefixLength < oldKeys.Length
            && prefixLength < newKeys.Length
            && KeysEqual(oldKeys[prefixLength], newKeys[prefixLength]))
        {
            cancellationToken.ThrowIfCancellationRequested();
            prefixLength++;
        }

        var suffixLength = 0;
        while (suffixLength < oldKeys.Length - prefixLength
            && suffixLength < newKeys.Length - prefixLength
            && KeysEqual(
                oldKeys[oldKeys.Length - suffixLength - 1],
                newKeys[newKeys.Length - suffixLength - 1]))
        {
            cancellationToken.ThrowIfCancellationRequested();
            suffixLength++;
        }

        var oldMiddleCount = oldKeys.Length - prefixLength - suffixLength;
        var newMiddleCount = newKeys.Length - prefixLength - suffixLength;
        var result = new List<SequenceMatch<T>>(
            prefixLength + oldMiddleCount + newMiddleCount + suffixLength);

        for (var index = 0; index < prefixLength; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(EqualMatch(
                oldItems[index],
                newItems[index],
                index,
                index));
        }

        if (oldMiddleCount > 0 || newMiddleCount > 0)
        {
            var matrixCells = (long)(oldMiddleCount + 1)
                * (newMiddleCount + 1);
            if (oldMiddleCount == 0 || newMiddleCount == 0)
            {
                AppendUnmatched(result, oldItems, newItems, prefixLength, oldMiddleCount,
                    prefixLength, newMiddleCount, cancellationToken);
            }
            else if (matrixCells <= DiffPerformanceOptions.MaximumSequenceMatrixCells)
            {
                var lcs = BuildLcs(
                    oldKeys,
                    newKeys,
                    prefixLength,
                    prefixLength,
                    oldMiddleCount,
                    newMiddleCount,
                    cancellationToken);
                result.AddRange(Backtrack(
                    oldItems,
                    newItems,
                    oldKeys,
                    newKeys,
                    prefixLength,
                    prefixLength,
                    oldMiddleCount,
                    newMiddleCount,
                    lcs,
                    cancellationToken));
            }
            else
            {
                AppendLarge(
                    result,
                    oldItems,
                    newItems,
                    oldKeys,
                    newKeys,
                    prefixLength,
                    prefixLength,
                    oldMiddleCount,
                    newMiddleCount,
                    cancellationToken);
            }
        }

        for (var index = 0; index < suffixLength; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var oldIndex = oldKeys.Length - suffixLength + index;
            var newIndex = newKeys.Length - suffixLength + index;
            result.Add(EqualMatch(
                oldItems[oldIndex],
                newItems[newIndex],
                oldIndex,
                newIndex));
        }

        return result;
    }

    private static int[,] BuildLcs(
        string[] oldKeys,
        string[] newKeys,
        int oldOffset,
        int newOffset,
        int oldCount,
        int newCount,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var table = new int[oldCount + 1, newCount + 1];
        for (var oldIndex = oldCount - 1; oldIndex >= 0; oldIndex--)
        {
            for (var newIndex = newCount - 1; newIndex >= 0; newIndex--)
            {
                if ((newIndex & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
                table[oldIndex, newIndex] = KeysEqual(
                    oldKeys[oldOffset + oldIndex],
                    newKeys[newOffset + newIndex])
                    ? table[oldIndex + 1, newIndex + 1] + 1
                    : Math.Max(
                        table[oldIndex + 1, newIndex],
                        table[oldIndex, newIndex + 1]);
            }
        }

        return table;
    }

    private static List<SequenceMatch<T>> Backtrack<T>(
        IReadOnlyList<T> oldItems,
        IReadOnlyList<T> newItems,
        string[] oldKeys,
        string[] newKeys,
        int oldOffset,
        int newOffset,
        int oldCount,
        int newCount,
        int[,] lcs,
        CancellationToken cancellationToken)
    {
        var result = new List<SequenceMatch<T>>();
        var oldIndex = 0;
        var newIndex = 0;

        while (oldIndex < oldCount && newIndex < newCount)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (KeysEqual(
                oldKeys[oldOffset + oldIndex],
                newKeys[newOffset + newIndex]))
            {
                result.Add(EqualMatch(
                    oldItems[oldOffset + oldIndex],
                    newItems[newOffset + newIndex],
                    oldOffset + oldIndex,
                    newOffset + newIndex));
                oldIndex++;
                newIndex++;
            }
            else if (lcs[oldIndex + 1, newIndex] >= lcs[oldIndex, newIndex + 1])
            {
                result.Add(new SequenceMatch<T>(
                    SequenceMatchKind.Deleted,
                    oldItems[oldOffset + oldIndex],
                    default,
                    oldOffset + oldIndex,
                    null));
                oldIndex++;
            }
            else
            {
                result.Add(new SequenceMatch<T>(
                    SequenceMatchKind.Added,
                    default,
                    newItems[newOffset + newIndex],
                    null,
                    newOffset + newIndex));
                newIndex++;
            }
        }

        AppendUnmatched(result, oldItems, newItems,
            oldOffset + oldIndex, oldCount - oldIndex,
            newOffset + newIndex, newCount - newIndex, cancellationToken);
        return result;
    }

    private static void AppendLarge<T>(
        List<SequenceMatch<T>> result,
        IReadOnlyList<T> oldItems,
        IReadOnlyList<T> newItems,
        string[] oldKeys,
        string[] newKeys,
        int oldOffset,
        int newOffset,
        int oldCount,
        int newCount,
        CancellationToken cancellationToken)
    {
        // A single dictionary is sufficient: only keys unique on the left
        // can become anchors, and only those need tracking on the right.
        var oldPositions = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < oldCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = oldKeys[oldOffset + index];
            if (!oldPositions.TryAdd(key, index)) oldPositions[key] = -1;
        }

        // Zero means missing, -1 repeated and a positive value is one-based.
        var newPositions = new int[oldCount];
        for (var index = 0; index < newCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (oldPositions.TryGetValue(newKeys[newOffset + index], out var oldIndex) && oldIndex >= 0)
                newPositions[oldIndex] = newPositions[oldIndex] == 0 ? index + 1 : -1;
        }

        var candidates = new List<int>();
        for (var index = 0; index < oldCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (newPositions[index] > 0) candidates.Add(newPositions[index] - 1);
        }

        // A moved first/last record must not crowd out all other matches.
        var selected = LongestIncreasingSubsequenceMask(candidates, cancellationToken);
        var oldStart = oldOffset;
        var newStart = newOffset;
        var candidate = 0;
        for (var index = 0; index < oldCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (newPositions[index] <= 0 || !selected[candidate++]) continue;
            var oldIndex = oldOffset + index;
            var newIndex = newOffset + newPositions[index] - 1;
            AppendGap(oldStart, oldIndex, newStart, newIndex);
            result.Add(EqualMatch(oldItems[oldIndex], newItems[newIndex], oldIndex, newIndex));
            oldStart = oldIndex + 1;
            newStart = newIndex + 1;
        }

        AppendGap(oldStart, oldOffset + oldCount, newStart, newOffset + newCount);

        void AppendGap(int left, int leftEnd, int right, int rightEnd)
        {
            // An insertion near a repeated run can shift its entire interior.
            // Recover the two exact edges of this gap without another matrix.
            while (left < leftEnd && right < rightEnd && KeysEqual(oldKeys[left], newKeys[right]))
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(EqualMatch(oldItems[left], newItems[right], left, right));
                left++;
                right++;
            }
            var tail = 0;
            while (leftEnd - tail > left && rightEnd - tail > right
                && KeysEqual(oldKeys[leftEnd - tail - 1], newKeys[rightEnd - tail - 1]))
            {
                cancellationToken.ThrowIfCancellationRequested();
                tail++;
            }
            AppendUnmatched(result, oldItems, newItems, left, leftEnd - left - tail,
                right, rightEnd - right - tail, cancellationToken);
            for (; tail > 0; tail--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(EqualMatch(oldItems[leftEnd - tail], newItems[rightEnd - tail],
                    leftEnd - tail, rightEnd - tail));
            }
        }
    }

    private static void AppendUnmatched<T>(
        List<SequenceMatch<T>> result,
        IReadOnlyList<T> oldItems,
        IReadOnlyList<T> newItems,
        int oldStart,
        int oldCount,
        int newStart,
        int newCount,
        CancellationToken cancellationToken)
    {
        for (var index = 0; index < oldCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(new SequenceMatch<T>(
                SequenceMatchKind.Deleted,
                oldItems[oldStart + index],
                default,
                oldStart + index,
                null));
        }

        for (var index = 0; index < newCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(new SequenceMatch<T>(
                SequenceMatchKind.Added,
                default,
                newItems[newStart + index],
                null,
                newStart + index));
        }
    }

    private static SequenceMatch<T> EqualMatch<T>(
        T oldItem,
        T newItem,
        int oldIndex,
        int newIndex)
    {
        return new SequenceMatch<T>(
            SequenceMatchKind.Equal,
            oldItem,
            newItem,
            oldIndex,
            newIndex);
    }

    private static bool KeysEqual(string? left, string? right)
    {
        return string.Equals(left, right, StringComparison.Ordinal);
    }

    private static List<SequenceMatch<T>> PairReplacements<T>(
        List<SequenceMatch<T>> raw,
        string[] oldKeys,
        string[] newKeys,
        Func<T, T, double>? similarity,
        double replacementThreshold,
        CancellationToken cancellationToken)
    {
        var result = new List<SequenceMatch<T>>(raw.Count);
        var index = 0;

        while (index < raw.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (raw[index].Kind == SequenceMatchKind.Equal)
            {
                result.Add(raw[index]);
                index++;
                continue;
            }

            var deleted = new List<SequenceMatch<T>>();
            var added = new List<SequenceMatch<T>>();
            while (index < raw.Count && raw[index].Kind != SequenceMatchKind.Equal)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var match = raw[index++];
                if (match.Kind == SequenceMatchKind.Deleted) deleted.Add(match);
                else added.Add(match);
            }

            var pairs = Math.Min(deleted.Count, added.Count);

            for (var pairIndex = 0; pairIndex < pairs; pairIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var oldItem = deleted[pairIndex].OldItem!;
                var newItem = added[pairIndex].NewItem!;
                // Repeated keys are deliberately excluded from the anchors.
                // A paired row can still match exactly (e.g. zero-filled blocks).
                var oldIndex = deleted[pairIndex].OldIndex!.Value;
                var newIndex = added[pairIndex].NewIndex!.Value;
                if (KeysEqual(oldKeys[oldIndex], newKeys[newIndex]))
                {
                    result.Add(EqualMatch(oldItem, newItem, oldIndex, newIndex));
                    continue;
                }
                var score = similarity?.Invoke(oldItem, newItem) ?? 1;
                if (score >= replacementThreshold)
                {
                    result.Add(new SequenceMatch<T>(
                        SequenceMatchKind.Modified,
                        oldItem,
                        newItem,
                        oldIndex,
                        newIndex));
                }
                else
                {
                    result.Add(deleted[pairIndex]);
                    result.Add(added[pairIndex]);
                }
            }

            var remainder = deleted.Count > pairs ? deleted : added;
            for (var remaining = pairs; remaining < remainder.Count; remaining++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(remainder[remaining]);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
}
