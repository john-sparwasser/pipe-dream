using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace PipeDream.Ui;

internal static class AssignmentPicker
{
    // Let users type 105 to jump to Level 105 without scrolling through all 512 entries.
    internal static void EnableNumberSearch(ComboBox picker)
    {
        picker.IsTextSearchEnabled = true;
        TextSearch.SetTextBinding(picker, new Binding
        {
            Converter = new FuncValueConverter<string, string>(label =>
                label is null || label.StartsWith("All ") ? label ?? "" : label.Split(' ')[^1])
        });
    }
}
