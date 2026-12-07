using System.Windows;
using System.Windows.Controls;
using Differ.App.ViewModels;

namespace Differ.App.Controls;

/// <summary>
/// Selects only the template required for a Word display row so virtualized
/// list containers never instantiate hidden paragraph, group and table trees
/// simultaneously.
/// </summary>
public sealed class WordDisplayRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? CollapsedTemplate { get; set; }

    public DataTemplate? ParagraphTemplate { get; set; }

    public DataTemplate? GroupTemplate { get; set; }

    public DataTemplate? TableTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        if (item is not WordDisplayRowViewModel row)
        {
            return base.SelectTemplate(item, container);
        }

        if (row.IsCollapsed)
        {
            return CollapsedTemplate;
        }

        if (row.IsGroup)
        {
            return GroupTemplate;
        }

        if (row.IsTable)
        {
            return TableTemplate;
        }

        return ParagraphTemplate;
    }
}
