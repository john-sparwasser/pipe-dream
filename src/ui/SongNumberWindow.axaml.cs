using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace PipeDream.Ui;

/// <summary>A song's number and section, asked for in a real window. <see cref="Result"/> is null when
/// cancelled; <see cref="Cleared"/> says Clear was pressed, so the song loses its number.</summary>
public partial class SongNumberWindow : Window
{
    public (int Number, bool Global)? Result { get; private set; }
    public (string Port, int Slot)? EffectSlot { get; private set; }
    private readonly bool isEffect;
    public bool Cleared { get; private set; }

    private TextBox entry = null!;
    private RadioButton globalButton = null!;

    public SongNumberWindow() => AvaloniaXamlLoader.Load(this);

    /// <summary>Opens on the song's current number, or <paramref name="free"/> for one that has none; Clear is only there when it has one.</summary>
    public SongNumberWindow((int Number, bool Global)? current, int? free = null) : this()
    {
        entry = this.GetControl<TextBox>("Entry");
        globalButton = this.GetControl<RadioButton>("GlobalButton");
        this.GetControl<Button>("ClearButton").IsEnabled = current is not null;
        if (current is { } c) { entry.Text = c.Number.ToString("X2"); globalButton.IsChecked = c.Global; }
        else entry.Text = free?.ToString("X2");
        Opened += (_, _) => { entry.Focus(); entry.SelectAll(); };
    }

    internal SongNumberWindow(string effectName) : this(null, null)
    {
        isEffect = true;
        Title = "Assign sound effect";
        this.GetControl<TextBlock>("Prompt").Text = $"{effectName} · Slot (hex 01–FF) and port";
        this.GetControl<Button>("ClearButton").IsVisible = false;
        globalButton.Content = "$1DF9";
        this.GetControl<RadioButton>("LocalButton").Content = "$1DFC";
        globalButton.IsChecked = true;
    }

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        if (!int.TryParse(entry.Text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int n) || n is < 1 or > 0xFF)
        {
            var problem = this.GetControl<TextBlock>("Problem");
            problem.Text = "Enter a hex number from 01 to FF.";
            problem.IsVisible = true;
            return;
        }
        if (isEffect) EffectSlot = (globalButton.IsChecked == true ? "1DF9" : "1DFC", n);
        else Result = (n, globalButton.IsChecked == true);
        Close();
    }

    private void OnClear(object? sender, RoutedEventArgs e)
    {
        Cleared = true;
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
