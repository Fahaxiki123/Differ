using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;

namespace Differ.App.Resources;

public static class SvnPropertyStrings
{
    private static readonly ResourceManager Manager = new("Differ.App.Resources.SvnPropertyStrings", typeof(SvnPropertyStrings).Assembly);

    public static string PropertyReadError => Get();
    public static string PropertyTooLarge => Get();
    public static string PropertyEncodingError => Get();
    public static string UnknownProperty => Get();
    public static string CountFormat => Get();
    public static string Expand => Get();
    public static string Collapse => Get();
    public static string Property => Get();
    public static string Current => Get();
    public static string OriginalValue => Get();
    public static string NewValue => Get();
    public static string Empty => Get();
    public static string EmptyHint => Get();
    public static string Added => Get();
    public static string Deleted => Get();
    public static string ReadFailed => Get();
    public static string MimeType => Get();
    public static string NeedsLock => Get();
    public static string Executable => Get();
    public static string EolStyle => Get();
    public static string Keywords => Get();
    public static string Ignore => Get();
    public static string GlobalIgnores => Get();
    public static string AutoProps => Get();
    public static string Externals => Get();
    public static string MergeInfo => Get();
    public static string Special => Get();
    public static string Other => Get();

    private static string Get([CallerMemberName] string name = "") =>
        Manager.GetString(name, CultureInfo.CurrentUICulture) ?? name;
}
