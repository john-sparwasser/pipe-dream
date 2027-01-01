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

    private TextBox numberBox = null!;
    private SpriteFields fields = null!;
    private SpriteEdit? edit;
    private Sprite initial, current;
    private readonly Dictionary<(int Number, int Extra), string?> drafts = [];

    public SpriteDataWindow() => AvaloniaXamlLoader.Load(this);

    internal SpriteDataWindow(Sprite s) : this(s, null) { }

    internal SpriteDataWindow(Sprite s, SpriteEdit? edit, bool placing = false) : this()
    {
        this.edit = edit;
        initial = current = s;
        numberBox = this.GetControl<TextBox>("NumberBox");
        numberBox.Text = s.Number.ToString("X2");
        fields = new(this);
        if (placing)
        {
            Title = "Insert sprite";
            this.GetControl<Button>("Apply").Content = "Use";
            this.GetControl<TextBlock>("PlacementHint").IsVisible = true;
        }
        numberBox.TextChanged += (_, _) => ChangeNumber();
        fields.ExtraChanged += ChangeExtra;
        fields.VariantChanged += value => current = current with { ExtraBytes = [value] };
        fields.Bytes.TextChanged += (_, _) => ValidateFields();
        ShowRecord();
    }

    private void ChangeNumber()
    {
        if (Parse(numberBox.Text, "0", "") is not { } d || d.Number == current.Number)
        {
            ValidateFields();
            return;
        }

        SaveDraft();
        // Catalog and placed records disambiguate a number shared by two sprites.
        // A manually typed slot can also address a custom shooter or generator.
        if (d.Number == initial.Number) current = initial;
        else
        {
            bool custom = edit?.HasCustomSlot(d.Number) == true;
            int extra = custom ? 2 : 0;
            if (custom ? current.HasCustomBit
                : !current.HasCustomBit && edit?.UsesSpriteProperties == true && SpriteProperties.Choices(d.Number) != null)
                extra |= current.Extra & 1;
            current = current with { Number = d.Number, Extra = extra, ExtraBytes = edit?.BytesFor(extra, d.Number, null) };
        }
        ShowRecord();
    }

    private void ChangeExtra(int extra)
    {
        SaveDraft();
        var previous = current.HasCustomBit && fields.ReadBytes(out var data) ? data : current.ExtraBytes;
        current = current with { Extra = extra, ExtraBytes = edit?.BytesFor(extra, current.Number, previous) };
        ShowRecord();
    }

    private void SaveDraft()
    {
        if (current.HasCustomBit) drafts[(current.Number, current.Extra)] = fields.Bytes.Text;
    }

    private void ShowRecord()
    {
        fields.Show(edit, current.Number, current.Extra, current.ExtraBytes, current.HasCustomBit);
        if (current.HasCustomBit && drafts.TryGetValue((current.Number, current.Extra), out var draft))
            fields.Bytes.Text = draft;
        ValidateFields();
    }

    private void ValidateFields()
    {
        var hint = this.GetControl<TextBlock>("ByteHint");
        bool valid = Parse(numberBox.Text, "0", "")?.Number == current.Number;
        if (current.HasCustomBit) valid &= fields.ReadBytes(out _);
        this.GetControl<Button>("Apply").IsEnabled = valid;
        hint.Text = current.HasCustomBit ? fields.Hint
            : edit?.UsesSpriteProperties != true ? null
            : current.Number is 0x83 or 0x84 ? "Small Mario gets a mushroom instead of a flower or feather."
            : current.Number == 0xBC ? "Values 1 and 3 both breathe fire."
            : null;
        hint.IsVisible = hint.Text != null;
    }

    /// <summary>Parse the fields; null when the extra bytes are not hex or exceed LM's cap (0xF
    /// bytes per record, 3 of them the base).</summary>
    internal static (int Number, int Extra, byte[]? ExtraBytes)? Parse(string? number, string? extra, string? hex)
    {
        if (!int.TryParse(number, System.Globalization.NumberStyles.HexNumber, null, out int n) || n is < 0 or > 0xFF) return null;
        if (!int.TryParse(extra, out int x) || x is < 0 or > 3) return null;
        return SpriteFields.TryParseBytes(hex, out var data) ? (n, x, data) : null;
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        ChangeNumber();
        if (Parse(numberBox.Text, "0", "") == null) return;
        var data = current.ExtraBytes;
        if (current.HasCustomBit && !fields.ReadBytes(out data)) return;
        Applied = (current.Number, current.Extra, data);
        Close();
    }
}
