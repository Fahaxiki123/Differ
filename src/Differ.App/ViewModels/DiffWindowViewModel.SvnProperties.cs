using System.Globalization;
using System.Text;
using Differ.App.Resources;
using Differ.App.Services;
using Differ.Core.Models;

namespace Differ.App.ViewModels;

public sealed partial class DiffWindowViewModel
{
    private static readonly CompositeFormat SvnPropertyCountFormat = CompositeFormat.Parse(SvnPropertyStrings.CountFormat);
    private bool _isSvnPropertiesExpanded;

    public IReadOnlyList<SvnPropertyRowViewModel> SvnProperties { get; private set; } = [];

    public bool HasSvnProperties => SvnProperties.Count != 0;

    public bool HasSvnPropertyErrors => SvnProperties.Any(row => row.Error is not null);

    public string SvnPropertiesSummary =>
        string.Format(CultureInfo.CurrentCulture, SvnPropertyCountFormat, SvnProperties.Count);

    public bool IsSvnPropertiesExpanded
    {
        get => _isSvnPropertiesExpanded;
        set => SetProperty(ref _isSvnPropertiesExpanded, value && HasSvnProperties);
    }

    internal void SetSvnProperties(IReadOnlyList<SvnPropertyChange> changes)
    {
        if (_isDisposed) return;
        SvnProperties = SvnPropertyRowViewModel.CreateRows(changes);
        if (!HasSvnProperties) IsSvnPropertiesExpanded = false;
        OnPropertyChanged(nameof(SvnProperties));
        OnPropertyChanged(nameof(HasSvnProperties));
        OnPropertyChanged(nameof(HasSvnPropertyErrors));
        OnPropertyChanged(nameof(SvnPropertiesSummary));
    }
}

public sealed class SvnPropertyRowViewModel
{
    private readonly SvnPropertyChange _change;

    private SvnPropertyRowViewModel(SvnPropertyChange change)
    {
        _change = change;
        // An empty temporary file can represent either absence or a zero-length value.
        Kind = change switch
        {
            { Error: not null } => DiffKind.Unsupported,
            _ when change.BaseValue == change.MineValue => DiffKind.Unchanged,
            { BaseValue.Length: 0 } => DiffKind.Added,
            { MineValue.Length: 0 } => DiffKind.Deleted,
            _ => DiffKind.Modified
        };
    }

    internal static IReadOnlyList<SvnPropertyRowViewModel> CreateRows(IReadOnlyList<SvnPropertyChange> changes) =>
        changes.Select(change => new SvnPropertyRowViewModel(change)).ToArray();

    public string Name => _change.Name;
    public string? Target => _change.Target;
    public string BaseValue => _change.BaseValue;
    public string MineValue => _change.MineValue;
    public string? Error => _change.Error;
    public DiffKind Kind { get; }

    public string Status => Kind switch
    {
        DiffKind.Added => SvnPropertyStrings.Added,
        DiffKind.Deleted => SvnPropertyStrings.Deleted,
        DiffKind.Modified => Strings.DiffModified,
        DiffKind.Unsupported => SvnPropertyStrings.ReadFailed,
        DiffKind.Unchanged when BaseValue.Length == 0 => SvnPropertyStrings.Empty,
        _ => Strings.DiffUnchanged
    };

    public string DisplayName => Name switch
    {
        "svn:mime-type" => SvnPropertyStrings.MimeType,
        "svn:needs-lock" => SvnPropertyStrings.NeedsLock,
        "svn:executable" => SvnPropertyStrings.Executable,
        "svn:eol-style" => SvnPropertyStrings.EolStyle,
        "svn:keywords" => SvnPropertyStrings.Keywords,
        "svn:ignore" => SvnPropertyStrings.Ignore,
        "svn:global-ignores" => SvnPropertyStrings.GlobalIgnores,
        "svn:auto-props" => SvnPropertyStrings.AutoProps,
        "svn:externals" => SvnPropertyStrings.Externals,
        "svn:mergeinfo" => SvnPropertyStrings.MergeInfo,
        "svn:special" => SvnPropertyStrings.Special,
        _ => SvnPropertyStrings.Other
    };
}
