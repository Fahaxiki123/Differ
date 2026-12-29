using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Differ.App.Resources;
using Differ.Core.Algorithms;
using Differ.Core.External;

namespace Differ.App.Services;

internal sealed record SvnPropertyChange(
    string? Target,
    string Name,
    string BaseValue,
    string MineValue,
    string? Error = null);

internal static partial class SvnPropertyReader
{
    private const long MaximumPairBytes = DiffPerformanceOptions.MaximumPropertyPairBytes;
    private const int MaximumTitlePath = 80;
    private const int MaxPath = 260;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static Task<SvnPropertyChange> ReadAsync(
        ExternalDiffSession session,
        CancellationToken cancellationToken)
    {
        // File opens and decoding also run off the dispatcher, even for tiny property values.
        return Task.Run(() => ReadSnapshots(session, cancellationToken), cancellationToken);
    }

    public static bool Matches(string? target, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(target) || !Path.IsPathFullyQualified(target)
            || !Path.IsPathFullyQualified(fullPath))
        {
            return false;
        }

        if (string.Equals(target, fullPath, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // TortoiseSVN 1.14.9 SVNDiff::DiffProps shortens both titles. Reproduce the
        // forward projection of a known path; never infer missing directories from a filename.
        if (!target.Contains("...", StringComparison.Ordinal))
        {
            return false;
        }

        if (fullPath.Length >= MaxPath)
        {
            fullPath = LongPathPattern().Replace(fullPath, "$1...$2");
            if (fullPath.Length >= MaxPath)
            {
                fullPath = fullPath[..(MaxPath - 2)];
            }
        }

        var buffer = new char[MaxPath];
        return PathCompactPathExW(buffer, fullPath, MaximumTitlePath, 0)
            && target.AsSpan().Equals(buffer.AsSpan(0, Array.IndexOf(buffer, '\0')), StringComparison.OrdinalIgnoreCase);
    }

    private static SvnPropertyChange ReadSnapshots(ExternalDiffSession session, CancellationToken cancellationToken)
    {
        var (target, name) = ParseTitles(session.Request);
        SvnPropertyChange Failure(string error) => new(target, name, string.Empty, string.Empty, error);

        // Failed sessions contain the original input paths. Never read those as snapshots.
        if (session.PreparationError is not null)
        {
            return Failure(session.InputSizeLimitExceeded ? SvnPropertyStrings.PropertyTooLarge : SvnPropertyStrings.PropertyReadError);
        }

        try
        {
            using var left = File.OpenRead(session.BaseSnapshotPath);
            using var right = File.OpenRead(session.MineSnapshotPath);
            if (left.Length > MaximumPairBytes || right.Length > MaximumPairBytes - left.Length)
            {
                return Failure(SvnPropertyStrings.PropertyTooLarge);
            }

            var baseValue = Decode(left, cancellationToken);
            var mineValue = Decode(right, cancellationToken);
            if (baseValue.Contains('\0') || mineValue.Contains('\0'))
            {
                return Failure(SvnPropertyStrings.PropertyEncodingError);
            }

            return new(target, name, baseValue, mineValue);
        }
        catch (DecoderFallbackException)
        {
            return Failure(SvnPropertyStrings.PropertyEncodingError);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            return Failure(SvnPropertyStrings.PropertyReadError);
        }
    }

    private static string Decode(FileStream stream, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return Utf8.GetString(bytes);
    }

    private static (string? Target, string Name) ParseTitles(ExternalDiffRequest request)
    {
        var left = ParseTitle(request.BaseDisplayName, isBase: true);
        var right = ParseTitle(request.MineDisplayName, isBase: false);
        if (left.HasValue && right.HasValue
            && string.Equals(left.Value.Target, right.Value.Target, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.Value.Name, right.Value.Name, StringComparison.Ordinal))
        {
            return left.Value;
        }

        // Revision-only, unfamiliar or inconsistent labels are still reviewable on their own.
        return (null, request.MineDisplayName ?? request.BaseDisplayName ?? SvnPropertyStrings.UnknownProperty);
    }

    private static (string Target, string Name)? ParseTitle(string? title, bool isBase)
    {
        const string separator = " - ";
        var split = title?.LastIndexOf(separator, StringComparison.Ordinal) ?? -1;
        if (title is null || split <= 0 || !Path.IsPathFullyQualified(title.AsSpan(0, split)))
        {
            return null;
        }

        var suffix = PropertyLabelPattern().Match(title[(split + separator.Length)..]);
        if (!suffix.Success || suffix.Groups["base"].Success != isBase)
        {
            return null;
        }

        return (title[..split], suffix.Groups["name"].Value);
    }

    // Added/changed properties use the file-side templates; removals use a separate
    // "Property" prefix and can include a base revision (TortoiseProc resources 2400–2411).
    [GeneratedRegex(@"^(?:属性 |Property )?(?<name>[A-Za-z_:][A-Za-z0-9_:.-]*?) *: *(?:(?<base>工作基础版本|基础版本|工作基础，版本 -?[0-9]+|Working Base(?:, Revision -?[0-9]+)?)|工作副本|工作版本|Working Copy)\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PropertyLabelPattern();

    [GeneratedRegex(@"^((?:[A-Za-z]:\\|\\\\)[^\\]+\\[^\\]+\\).*(\\[^\\]+\\[^\\]+)\z")]
    private static partial Regex LongPathPattern();

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PathCompactPathExW([Out] char[] result, string path, uint maximumLength, uint flags);
}
