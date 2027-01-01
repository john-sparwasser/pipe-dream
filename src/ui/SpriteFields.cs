using Avalonia.Controls;
using Avalonia.Input;

namespace PipeDream.Ui;

/// <summary>The same controls serve the next placement, the current selection
/// and manual entry. The sprite type determines which fields exist.</summary>
internal sealed class SpriteFields
{
    private readonly ComboBox behavior;
    private readonly TextBlock label, bytesLabel;
    private readonly CheckBox bit;
    internal TextBox Bytes { get; }
    private bool syncing;
    private int byteCount;
    private string original = "";

    internal event Action<int>? ExtraChanged;
    internal event Action<byte>? VariantChanged;

    internal SpriteFields(Window owner, string prefix = "")
    {
        behavior = owner.GetControl<ComboBox>(prefix == "" ? "ExtraBox" : prefix + "SpriteBits");
        label = owner.GetControl<TextBlock>(prefix + "BitsLabel");
        bit = owner.GetControl<CheckBox>(prefix + "ExtraBit");
        bytesLabel = owner.GetControl<TextBlock>(prefix + "BytesLabel");
        Bytes = owner.GetControl<TextBox>(prefix + "BytesBox");

        behavior.SelectionChanged += (_, _) =>
        {
            if (syncing || !behavior.IsVisible || behavior.SelectedIndex < 0) return;
            if (variant) VariantChanged?.Invoke((byte)behavior.SelectedIndex);
            else ExtraChanged?.Invoke(behavior.SelectedIndex);
        };
        bit.IsCheckedChanged += (_, _) =>
        {
            if (!syncing && bit.IsVisible && bit.IsChecked is bool set)
                ExtraChanged?.Invoke(set ? 3 : 2);
        };
    }

    internal void Show(SpriteEdit? edit, int number, int extra, byte[]? bytes, bool custom, bool mixedBytes = false)
    {
        syncing = true;
        ShowBehavior(edit, custom ? -1 : number, extra, bytes);
        bit.IsVisible = custom;
        bit.IsChecked = extra < 0 ? null : extra == 3;
        ShowBytes(edit, number, extra, bytes, custom && number >= 0 && extra >= 2, mixedBytes);
        syncing = false;
    }

    private bool variant;
    private static readonly string[] Exits = ["Exit 0", "Exit 1", "Exit 2", "Exit 3"];

    private void ShowBehavior(SpriteEdit? edit, int number, int extra, byte[]? bytes)
    {
        var options = edit?.UsesSpriteProperties == true ? SpriteProperties.Variants.GetValueOrDefault(number) : null;
        var pair = edit?.UsesSpriteProperties == true ? SpriteProperties.Choices(number) : null;
        variant = options != null;
        string[] items = options?.Options ?? (pair is { } p ? [p.Clear, p.Set] : number == Sprite.GoalTape ? Exits : []);
        label.Text = options?.Label ?? number switch
        {
            Sprite.GoalTape => "Exit",
            0x09 => "Bounce",
            0x64 => "Length",
            _ => "Behavior",
        };
        label.IsVisible = behavior.IsVisible = items.Length != 0;
        if (behavior.ItemsSource is not string[] old || !old.SequenceEqual(items)) behavior.ItemsSource = items;
        behavior.SelectedIndex = items.Length == 0 || extra < 0 ? -1
            : variant ? (bytes?.FirstOrDefault() ?? 0) & 3 : extra;
    }

    private void ShowBytes(SpriteEdit? edit, int number, int extra, byte[]? bytes, bool custom, bool mixed)
    {
        byteCount = custom ? edit?.CustomByteCount(number, extra, bytes) ?? bytes?.Length ?? 0 : 0;
        bytesLabel.IsVisible = Bytes.IsVisible = custom;
        Bytes.IsEnabled = byteCount > 0;
        Bytes.Watermark = byteCount == 0 ? "None" : mixed ? "Mixed" : "00 1F …";
        ToolTip.SetTip(Bytes, Hint);
        var data = new byte[byteCount];
        if (bytes != null) Array.Copy(bytes, data, Math.Min(bytes.Length, byteCount));
        original = mixed ? "" : Format(data);
        Bytes.Text = original;
    }

    internal string Hint => byteCount == 0 ? "No extra bytes configured for this bit setting."
        : byteCount == 1 ? "Enter one hexadecimal byte, such as 1F."
        : $"Enter {byteCount} hexadecimal bytes separated by spaces.";

    private static string Format(byte[] data) => string.Join(' ', data.Select(b => b.ToString("X2")));

    internal bool ReadBytes(out byte[]? data)
    {
        return TryParseBytes(Bytes.Text, out data) && (data?.Length ?? 0) == byteCount;
    }

    internal static bool TryParseBytes(string? hex, out byte[]? data)
    {
        data = null;
        var parts = (hex ?? "").Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 12) return false;
        if (parts.Length == 0) return true;
        var values = new byte[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!byte.TryParse(parts[i], System.Globalization.NumberStyles.HexNumber, null, out values[i])) return false;
        data = values;
        return true;
    }

    // Commit the entire field once, so a paste or several keystrokes need one undo.
    internal void WireInlineBytes(Action<byte[]> save)
    {
        Bytes.TextChanged += (_, _) =>
        {
            bool valid = Bytes.Text == original || ReadBytes(out _);
            DataValidationErrors.SetErrors(Bytes, valid ? null : [Hint]);
        };
        Bytes.LostFocus += (_, _) => Commit();
        Bytes.KeyDown += (_, e) =>
        {
            if (e.Key == Key.S && Hotkeys.CommandOnly(e.KeyModifiers)) { Commit(); return; }
            if (e.Key == Key.Escape) Bytes.Text = original;
            else if (e.Key == Key.Enter) Commit();
            else return;
            e.Handled = true;
        };

        void Commit()
        {
            if (syncing || !Bytes.IsVisible || Bytes.Text == original) return;
            if (!ReadBytes(out var data) || data == null) { Bytes.Text = original; return; }
            original = Format(data);
            Bytes.Text = original;
            save(data);
        }
    }
}
