using System.Buffers;

namespace Differ.Core.Algorithms;

public enum WhitespaceComparisonMode
{
    Exact,
    Semantic,
    IgnoreAll
}

/// <summary>
/// Normalizes layout-only whitespace and invisible characters for document
/// comparison while preserving semantically significant boundaries such as
/// spaces between Latin words or numbers.
/// </summary>
public static class SemanticTextNormalizer
{
    public static bool IsIgnorableFormattingChar(char character) =>
        character is '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF' or '\u00AD';

    public static bool IsLayoutWhitespace(char character) =>
        char.IsWhiteSpace(character);

    public static bool IsBlank(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (!IsLayoutWhitespace(character) && !IsIgnorableFormattingChar(character))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsWordJoiningChar(char character) =>
        !char.IsSurrogate(character)
        && ((char.IsLetterOrDigit(character) && !IsCjkOrFullWidth(character))
            || character == '_');

    public static bool IsCjkOrFullWidth(char character) =>
        character is (>= '\u3000' and <= '\u33FF')
            or (>= '\u3400' and <= '\u4DBF')
            or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uAC00' and <= '\uD7AF')
            or (>= '\uF900' and <= '\uFAFF')
            or (>= '\uFE10' and <= '\uFE6F')
            or (>= '\uFF00' and <= '\uFFEF');

    public static string Normalize(
        string? value,
        WhitespaceComparisonMode mode,
        bool ignoreCase)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (mode == WhitespaceComparisonMode.Exact)
        {
            return ignoreCase ? value.ToUpperInvariant() : value;
        }

        if (mode == WhitespaceComparisonMode.IgnoreAll)
        {
            return NormalizeIgnoreAll(value, ignoreCase);
        }

        return NormalizeSemantic(value, ignoreCase);
    }

    private static string NormalizeIgnoreAll(string value, bool ignoreCase)
    {
        var needsChange = false;
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (IsLayoutWhitespace(character)
                || IsIgnorableFormattingChar(character)
                || (ignoreCase && char.ToUpperInvariant(character) != character))
            {
                needsChange = true;
                break;
            }
        }

        if (!needsChange)
        {
            return value;
        }

        char[]? rented = null;
        Span<char> buffer = value.Length <= 256
            ? stackalloc char[256]
            : (rented = ArrayPool<char>.Shared.Rent(value.Length));
        try
        {
            var written = 0;
            for (var index = 0; index < value.Length; index++)
            {
                var character = value[index];
                if (IsLayoutWhitespace(character) || IsIgnorableFormattingChar(character))
                {
                    continue;
                }

                buffer[written++] = ignoreCase ? char.ToUpperInvariant(character) : character;
            }

            return written == 0 ? string.Empty : new string(buffer[..written]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    public static string NormalizeSemantic(string value, bool ignoreCase)
    {
        if (value.Length == 0)
        {
            return string.Empty;
        }

        // Fast-path scan: return the original string without allocating when
        // the text is already semantically normalized.
        var alreadyNormalized = true;
        var lastIndex = value.Length - 1;
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (IsIgnorableFormattingChar(character))
            {
                alreadyNormalized = false;
                break;
            }

            if (IsLayoutWhitespace(character))
            {
                if (character != ' '
                    || index == 0
                    || index == lastIndex
                    || !IsWordJoiningChar(value[index - 1])
                    || !IsWordJoiningChar(value[index + 1]))
                {
                    alreadyNormalized = false;
                    break;
                }

                continue;
            }

            if (ignoreCase && char.ToUpperInvariant(character) != character)
            {
                alreadyNormalized = false;
                break;
            }
        }

        if (alreadyNormalized)
        {
            return value;
        }

        char[]? rented = null;
        Span<char> buffer = value.Length <= 256
            ? stackalloc char[256]
            : (rented = ArrayPool<char>.Shared.Rent(value.Length));
        try
        {
            var written = 0;
            var pendingSpace = false;
            var lastVisible = '\0';
            var hasVisible = false;

            for (var index = 0; index < value.Length; index++)
            {
                var character = value[index];
                if (IsIgnorableFormattingChar(character))
                {
                    continue;
                }

                if (IsLayoutWhitespace(character))
                {
                    if (hasVisible)
                    {
                        pendingSpace = true;
                    }

                    continue;
                }

                if (pendingSpace)
                {
                    if (IsWordJoiningChar(lastVisible) && IsWordJoiningChar(character))
                    {
                        buffer[written++] = ' ';
                    }

                    pendingSpace = false;
                }

                buffer[written++] = ignoreCase ? char.ToUpperInvariant(character) : character;
                lastVisible = character;
                hasVisible = true;
            }

            return written == 0 ? string.Empty : new string(buffer[..written]);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<char>.Shared.Return(rented);
            }
        }
    }
}
