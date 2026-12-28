using System.Windows.Controls;
using Differ.App.Resources;
using Differ.App.ViewModels;

namespace Differ.App;

public partial class SvnPropertiesView : UserControl
{
    public SvnPropertiesView()
    {
        InitializeComponent();
        DataContextChanged += (_, args) =>
        {
            // History comparisons don't necessarily describe a working copy.
            bool workingCopy = args.NewValue is IReadOnlyList<SvnPropertyRowViewModel> rows
                && rows.Count > 0 && rows.All(row => row.Target is not null);
            BaseHeader.Text = workingCopy ? Strings.BaseSide : SvnPropertyStrings.OriginalValue;
            MineHeader.Text = workingCopy ? SvnPropertyStrings.Current : SvnPropertyStrings.NewValue;
        };
    }
}
