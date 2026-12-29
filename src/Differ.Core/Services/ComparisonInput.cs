using Differ.Core.Algorithms;

namespace Differ.Core.Services;

/// <summary>Use the same routing before copying and when selecting the text adapter.</summary>
public static class ComparisonInput
{
    public static bool UsesTextAdapter(string path) => Route(path) == InputRoute.Text;

    internal static long MaximumSnapshotBytes(string path) => Route(path) switch
    {
        InputRoute.Binary => DiffPerformanceOptions.MaximumBinaryFileBytes,
        InputRoute.Office => DiffPerformanceOptions.MaximumOfficeSnapshotBytes,
        _ => DiffPerformanceOptions.MaximumTextFileBytes
    };

    // Unknown extensions still need content detection. CSV and RTF have
    // dedicated adapters, but they use the same bounded text reader.
    private static InputRoute Route(string path) => Path.GetExtension(path).ToUpperInvariant() switch
    {
        ".DOC" or ".DOCX" or ".XLS" or ".XLSX" or ".XLSM" => InputRoute.Office,
        ".CSV" or ".RTF" => InputRoute.StructuredText,
        ".DOCM" or ".DOTX" or ".XLSB" or ".PDF" or ".PNG" or ".JPG" or ".JPEG" or ".GIF" or ".BMP"
            or ".ZIP" or ".7Z" or ".RAR" or ".EXE" or ".DLL" => InputRoute.Binary,
        _ => InputRoute.Text
    };

    private enum InputRoute { Text, StructuredText, Office, Binary }
}
