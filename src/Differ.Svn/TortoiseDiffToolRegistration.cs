using System.Collections.ObjectModel;

namespace Differ.Svn;

public static class TortoiseDiffToolRegistration
{
    private static readonly ReadOnlyCollection<string> Extensions =
        Array.AsReadOnly(
        [
            ".txt", ".md", ".log", ".ini", ".config", ".csv",
            ".cs", ".java", ".cpp", ".c", ".h",
            ".js", ".ts", ".jsx", ".tsx", ".vue",
            ".py", ".lua", ".go", ".rs",
            ".xml", ".json", ".yaml", ".yml",
            ".html", ".css", ".scss", ".sql",
            ".docx", ".doc", ".rtf", ".xlsx", ".xlsm", ".xls"
        ]);

    public static IReadOnlyList<string> SupportedExtensions => Extensions;

    public static string BuildCommand(string executablePath)
    {
        return BuildCommonCommand(executablePath)
            + " --base-revision %brev --mine-revision %yrev"
            + " --file-name %fname --source tortoisesvn";
    }

    public static string BuildPropertyCommand(string executablePath)
    {
        // TortoiseSVN's property viewer substitutes only the two files and titles.
        return BuildCommonCommand(executablePath) + " --source tortoisesvn-props";
    }

    private static string BuildCommonCommand(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);

        var fullPath = Path.GetFullPath(executablePath);
        if (fullPath.Contains('"'))
        {
            throw new ArgumentException(
                "The executable path cannot contain a quotation mark.",
                nameof(executablePath));
        }

        return $"\"{fullPath}\" --base %base --mine %mine"
            + " --base-name %bname --mine-name %yname";
    }
}
