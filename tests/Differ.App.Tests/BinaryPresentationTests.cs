using System.IO;
using Differ.App.Services;
using Differ.App.ViewModels;
using Differ.Core.Algorithms;
using Differ.Core.Models;
using Differ.Formats.Binary;

namespace Differ.App.Tests;

public sealed class BinaryPresentationTests
{
    [Fact]
    public async Task BinaryRowsKeepByteHighlightsOffsetsAndExportAcrossCacheEvictionAsync()
    {
        var root = Directory.CreateTempSubdirectory("Differ.Binary.");
        try
        {
            var oldPath = Path.Combine(root.FullName, "old.bin");
            var newPath = Path.Combine(root.FullName, "new.bin");
            var html = Path.Combine(root.FullName, "changes.html");
            var content = new byte[DiffPerformanceOptions.BinaryRenderedRowCacheSize * 16 + 2];
            content[0] = 10;
            content[^1] = 255;
            await File.WriteAllBytesAsync(oldPath, content);
            content[0] = 11;
            await File.WriteAllBytesAsync(newPath, content);
            var document = await new BinaryDiffAdapter().CompareAsync(new DiffRequest
            {
                RelativePath = "working.bin",
                BaseFilePath = oldPath,
                CurrentFilePath = newPath
            }, CancellationToken.None);
            var view = ComparisonPresentationBuilder.Build(document, CancellationToken.None);
            var first = Assert.Single(view.ChangedTextRows);
            var overview = Assert.Single(view.ChangedRows);
            Assert.NotNull(first.BinaryCache);
            Assert.Same(first.BinaryCache, overview.BinaryCache);
            Assert.Same(first, view.InteractionIndex.OldLineLookup[0]);
            Assert.Equal("0A", Assert.Single(first.OldSegments, segment => segment.IsChanged).Text.Trim());
            Assert.Equal("0B", Assert.Single(first.NewSegments, segment => segment.IsChanged).Text.Trim());
            Assert.Equal("00 FF", view.AllTextRows[^1].NewText);
            Assert.Equal(content.Length - 2, view.AllTextRows[^1].NewIndex);
            Assert.StartsWith("0A ", first.OldText, StringComparison.Ordinal);
            Assert.StartsWith("0B ", first.NewText, StringComparison.Ordinal);
            Assert.Equal(first.OldText, overview.OldValue);
            Assert.Equal(first.NewText, overview.NewValue);
            Assert.Equal("0B", Assert.Single(first.NewSegments, segment => segment.IsChanged).Text.Trim());

            await ComparisonExportService.ExportHtmlAsync(document, "diff", html, [oldPath, newPath]);
            var report = await File.ReadAllTextAsync(html);
            Assert.Contains("0A 00 00", report, StringComparison.Ordinal);
            Assert.Contains("0B 00 00", report, StringComparison.Ordinal);
            Assert.DoesNotContain("00 FF", report, StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
