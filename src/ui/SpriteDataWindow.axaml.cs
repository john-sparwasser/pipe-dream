using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace PipeDream.Ui;

/// <summary>
/// Lunar Magic's manual sprite fields, for the next placement or one selected sprite.
/// Position stays the canvas's job.
/// </summary>
public partial class SpriteDataWindow : Window
{
    /// <summary>The data to write, when Apply was pressed.</summary>
    public (int Number, int Extra, byte[]? ExtraBytes)? Applied { get; private set; }

    private TextBox numberBox = null!, bytesBox = null!;
    private ComboBox extraBox = null!;
    private TextBlock bytes = null!;

    public SpriteDataWindow() => AvaloniaXamlLoader.Load(this);

    internal SpriteDataWindow(Sprite s) : this(s, null) { }

    internal SpriteDataWindow(Sprite s, SpriteEdit? edit, bool placing = false) : this()
    {
        numberBox = this.GetControl<TextBox>("NumberBox");
        extraBox = this.GetControl<ComboBox>("ExtraBox");
        bytesBox = this.GetControl<TextBox>("BytesBox");
        bytes = this.GetControl<TextBlock>("Bytes");
        if (placing)
        {
            Title = "Insert sprite";
            this.GetControl<Button>("Apply").Content = "Use";
            this.GetControl<TextBlock>("PlacementHint").IsVisible = true;
        }
        numberBox.Text = s.Number.ToString("X2");
        var label = this.GetControl<TextBlock>("BitsLabel");
        ShowBits(extraBox, label, edit, s.Number, s.Extra);
        bytesBox.Text = Format(s.ExtraBytes);
        var current = (s.Number, s.Extra);
        var drafts = new Dictionary<(int, int), string?>();
        void ChangeRecord()
        {
            if (Parse(numberBox.Text, extraBox.SelectedIndex.ToString(), "") is { } d && current != (d.Number, d.Extra))
            {
                drafts[current] = bytesBox.Text;
                current = (d.Number, d.Extra);
                ShowBits(extraBox, label, edit, d.Number, d.Extra);
                var previous = Parse("0", "0", bytesBox.Text)?.ExtraBytes;
                bytesBox.Text = drafts.TryGetValue(current, out var draft) ? draft
                    : Format(edit?.BytesFor(d.Extra, d.Number, previous));
            }
            ShowRecordSize();
        }
        numberBox.TextChanged += (_, _) => ChangeRecord();
        extraBox.SelectionChanged += (_, _) => ChangeRecord();
        bytesBox.TextChanged += (_, _) => ShowRecordSize();
        ShowRecordSize();
    }

    private static string Format(byte[]? values)
        => values is null ? "" : string.Join(' ', values.Select(b => b.ToString("X2")));

    private static readonly string[] Bits = ["0 · Standard", "1 · Standard + bit", "2 · Custom", "3 · Custom + bit"];
    private static readonly string[] Exits = ["0 · Exit 0", "1 · Exit 1", "2 · Exit 2", "3 · Exit 3"];

    internal static void ShowBits(ComboBox box, TextBlock label, SpriteEdit? edit, int number, int extra)
    {
        var choices = edit?.UsesSpriteProperties == true ? SpriteProperties.Choices(number) : null;
        label.Text = choices.HasValue ? "Behavior" : "Extra bits";
        string[] options = choices is { } c ? [$"0 · {c.Clear}", $"1 · {c.Set}", Bits[2], Bits[3]]
            : number == Sprite.GoalTape ? Exits : Bits;
        if (box.ItemsSource is not string[] current || !current.SequenceEqual(options))
            box.ItemsSource = options;
        box.SelectedIndex = extra;
    }

    /// <summary>Parse the fields; null when the extra bytes are not hex or exceed LM's cap (0xF
    /// bytes per record, 3 of them the base).</summary>
    internal static (int Number, int Extra, byte[]? ExtraBytes)? Parse(string? number, string? extra, string? hex)
    {
        if (!int.TryParse(number, System.Globalization.NumberStyles.HexNumber, null, out int n) || n is < 0 or > 0xFF) return null;
        if (!int.TryParse(extra, out int x) || x is < 0 or > 3) return null;
        var parts = (hex ?? "").Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 12) return null;
        var eb = new byte[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!byte.TryParse(parts[i], System.Globalization.NumberStyles.HexNumber, null, out eb[i])) return null;
        return (n, x, eb.Length > 0 ? eb : null);
    }

    private void ShowRecordSize()
    {
        var p = Parse(numberBox.Text, extraBox.SelectedIndex.ToString(), bytesBox.Text);
        this.GetControl<Button>("Apply").IsEnabled = p is not null;
        bytes.Text = p is { } d ? $"record: {3 + (d.ExtraBytes?.Length ?? 0)} bytes" : "not a valid record";
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        if (Parse(numberBox.Text, extraBox.SelectedIndex.ToString(), bytesBox.Text) is not { } d) return;
        Applied = d;
        Close();
    }
}
