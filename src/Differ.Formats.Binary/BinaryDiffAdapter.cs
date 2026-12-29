using System.Globalization;
using System.Text;
using Differ.Core.Abstractions;
using Differ.Core.Algorithms;
using Differ.Core.Models;
using Differ.Formats.Binary.Resources;

namespace Differ.Formats.Binary;

/// <summary>
/// Byte-level fallback adapter for every format the structured adapters do
/// not cover. Registered last in the adapter chain with a catch-all
/// <see cref="CanHandle"/>, mirroring Beyond Compare's hex comparison mode.
/// </summary>
public sealed class BinaryDiffAdapter : IFileDiffAdapter
{
    private static readonly CompositeFormat FileTooLargeFormat =
        CompositeFormat.Parse(BinaryStrings.FileTooLargeFormat);

    public FileKind FileKind => FileKind.Binary;

    public bool CanHandle(string path)
    {
        return true;
    }

    public async Task<DiffDocument> CompareAsync(
        DiffRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var oldBytes = await ReadAllAsync(
                request.BaseFilePath,
                cancellationToken)
            .ConfigureAwait(false);
        var newBytes = await ReadAllAsync(
                request.CurrentFilePath,
                cancellationToken)
            .ConfigureAwait(false);

        // Identical bytes short-circuit before line materialization and
        // alignment, which is the common case for untouched snapshots.
        cancellationToken.ThrowIfCancellationRequested();
        if (oldBytes.AsSpan().SequenceEqual(newBytes))
        {
            return new DiffDocument
            {
                RelativePath = request.RelativePath,
                FileKind = FileKind.Binary,
                BaseRevision = request.BaseRevision,
                Nodes = [],
                Summary = new DiffSummary(0, 0, 0, 0, 0, 0, 0),
                Warnings = []
            };
        }

        cancellationToken.ThrowIfCancellationRequested();
        var nodes = DeferredBinaryNodeList.Create(oldBytes, newBytes,
            request.Options.IncludeUnchanged, cancellationToken);

        return new DiffDocument
        {
            RelativePath = request.RelativePath,
            FileKind = FileKind.Binary,
            BaseRevision = request.BaseRevision,
            Nodes = nodes,
            Summary = nodes.Summary,
            Warnings = []
        };
    }

    private static async Task<byte[]> ReadAllAsync(
        string? path,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return [];
        }

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        var length = stream.Length;
        if (length > DiffPerformanceOptions.MaximumBinaryFileBytes)
        {
            throw new IOException(string.Format(
                CultureInfo.CurrentCulture,
                FileTooLargeFormat,
                length,
                DiffPerformanceOptions.MaximumBinaryFileBytes));
        }

        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }
}
