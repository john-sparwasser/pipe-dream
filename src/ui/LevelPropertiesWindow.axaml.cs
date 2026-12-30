using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;

namespace PipeDream.Ui;

/// <summary>
/// Everything that is a property OF a level rather than of its contents: the five header
/// bytes (CONTRACT §4) and the main entrance / entry settings, which live in their own
/// bank-05 tables rather than in the header.
///
/// The fields are grouped by what a setting DOES, not by which record it packs into — a
/// level's height and its screen count are one decision even though one is the header's and
/// the other Lunar Magic's. The two records are read out at the foot for anyone who wants the
/// bytes. The level's GFX sets are NOT here: they are the Graphics tab's Header button, beside
/// the files they choose.
///
/// Edits are STAGED and only committed on Apply. Every header field forces a full reparse —
/// the tileset drives object dispatch, the palette fields drive every tile cache — which is
/// far too expensive to run on each tick of a control.
/// </summary>
public partial class LevelPropertiesWindow : Window
{
    private LevelHeader header;
    private MainEntrance entry;
    private bool hasHeaderOverride;
    private Services.LevelChoices choices;

    /// <summary>Set on Apply: the staged header (null = unchanged) and entry settings.</summary>
    public LevelHeader? AppliedHeader { get; private set; }
    /// <summary>The edited assignments, returned only when the user applies the level properties.</summary>
    public IReadOnlyList<UberCall>? AppliedUber { get; private set; }
    public MainEntrance? AppliedEntry { get; private set; }
    public bool RevertRequested { get; private set; }
    /// <summary>Set on Apply: whether layer 2 should be an object layer.</summary>
    public bool? AppliedLayer2Objects { get; private set; }

    private bool layer2Objects, layer2Locked;
    private string? ownSong;

    public LevelPropertiesWindow() => AvaloniaXamlLoader.Load(this);

    /// <summary>The choice lists come in already resolved: several are read out of the ROM's
    /// own tables, and this layer holds no ROM (see EditorSession.LevelOptionChoices).</summary>
    /// <param name="uber">The session that supplies level assignments when a project is open.</param>
    /// <param name="ownSong">The song the level plays instead of its header's, as a list shows it, or null.</param>
    /// <param name="layer2">Whether layer 2 is objects, and whether that is the ROM's own (so it cannot be dropped).</param>
    public LevelPropertiesWindow(LevelHeader h, MainEntrance e, bool headerOverridden,
                                 Services.LevelChoices c, Services.EditorSession? uber = null,
                                 (bool Objects, bool Locked) layer2 = default, string? ownSong = null) : this()
    {
        header = h;
        entry = e;
        hasHeaderOverride = headerOverridden;
        choices = c;
        this.uber = uber;
        this.ownSong = ownSong;
        (layer2Objects, layer2Locked) = layer2;
        Build();
        var sv = this.GetControl<ScrollViewer>("FieldsScroll");
        var fade = this.GetControl<Border>("ScrollFade");
        void Fade() => fade.IsVisible = sv.Offset.Y < sv.Extent.Height - sv.Viewport.Height - 1;
        sv.ScrollChanged += (_, _) => Fade();
    }

    /// <summary>Display only: "0 — slot 0" becomes a dim mono "00" and the meaning beside it.</summary>
    /// One TextBlock of two runs, not two TextBlocks: the mono and the UI font have different
    /// line metrics, so side-by-side blocks centre differently and the meaning rode high.
    /// Runs share a baseline.
    private static Control ItemView(string? s)
    {
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var parts = (s ?? "").Split(" — ", 2);
        if (parts.Length == 2)
        {
            var code = new Avalonia.Controls.Documents.Run(parts[0].Length == 1 ? "0" + parts[0] : parts[0]);
            code.Classes.Add("code");
            text.Inlines!.Add(code);
            text.Inlines.Add(new Avalonia.Controls.Documents.Run(
                "  " + parts[1].Replace(", not in the project (the music fades)", " (not in project)")));
        }
        else text.Text = s;
        return text;
    }

    private readonly Services.EditorSession? uber;
    private IReadOnlyList<UberCall>? editedCalls;

    // Avalonia's name generator also emits HeaderBytes/EntryBytes, but those are backed by
    // fields that only InitializeComponent() assigns — this window loads its XAML directly, so
    // they stay null. Look the controls up explicitly, under names that do not collide.
    private TextBlock HeaderReadout => this.GetControl<TextBlock>("HeaderBytes");
    private TextBlock EntryReadout => this.GetControl<TextBlock>("EntryBytes");

    private void Build()
    {
        this.GetControl<Button>("RevertBtn").IsEnabled = hasHeaderOverride;
        LevelFields();
        PaletteFields();
        PlayFields();
        ScrollingFields();
        EntryFields();
        UberFields();
        SpriteFields();
        Refresh();
    }

    // Staging helpers: each names the record it writes, so a row below reads as its label,
    // its control and the one field it sets.
    private void H(Control c) => this.GetControl<StackPanel>("Fields").Children.Add(c);
    private Action<int> SetH(Func<int, LevelHeader> set) => v => { header = set(v); Refresh(); };
    private Action<int> SetE(Func<int, MainEntrance> set) => v => { entry = set(v); Refresh(); };
    // A field packed as bits of a wider one: read and write bit `b` of `whole`.
    private Action<bool> SetEBit(Func<int> whole, int b, Func<int, MainEntrance> set)
        => on => { entry = set(on ? whole() | 1 << b : whole() & ~(1 << b)); Refresh(); };

    /// <summary>The level itself: mode, layer 2, and its size.</summary>
    private void LevelFields()
    {
        H(Section("Level"));
        H(Choice("Level mode", header.LevelMode, choices.LevelMode, SetH(v => header with { LevelMode = v })));
        // Under the mode because the two go together: a background level's mode usually never
        // loads layer-2 objects, so turning this on means picking a mode that does.
        // A labelled row rather than a Check: it reads as a field of the level beside the mode.
        var l2 = new CheckBox { IsChecked = layer2Objects, VerticalAlignment = VerticalAlignment.Center };
        l2.IsCheckedChanged += (_, _) => layer2Objects = l2.IsChecked == true;
        if (layer2Locked)
        {
            l2.IsEnabled = false;
            ToolTip.SetTip(l2, "The ROM ships this level's layer 2 as objects; there is no background image to go back to.");
        }
        else ToolTip.SetTip(l2, "Give layer 2 an editable object layer instead of a background image. Pick a level mode that loads layer-2 objects too.");
        H(Row("Layer 2", l2));
        H(Number("Screens", header.Screens, 1, 32, SetH(v => header with { Screens = v })));
        // LM's level height: an index into a 32-entry LUT, and W columns of that height have to
        // fit the tilemap — the session refuses a pair that does not, which is why this is the
        // one place the two dimensions are next to each other.
        H(Choice("Height", entry.HeightIndex, choices.Height, SetE(v => entry with { HeightIndex = v })));
    }

    /// <summary>The colour blocks the level starts from.</summary>
    private void PaletteFields()
    {
        // "Base": these four pick the ROM's built-in colour blocks the level STARTS from — the
        // Palette tab edits colours on top of whatever they assemble.
        H(Section("Base palettes"));
        H(Number("FG palette", header.FgPalette, 0, 7, SetH(v => header with { FgPalette = v })));
        H(Number("BG palette", header.BgPalette, 0, 7, SetH(v => header with { BgPalette = v })));
        H(Number("Sprite palette", header.SpritePalette, 0, 7, SetH(v => header with { SpritePalette = v })));
        H(Number("Back area color", header.BackAreaColor, 0, 7, SetH(v => header with { BackAreaColor = v })));
        // The level's GFX sets used to sit here. They are the Graphics tab's Header button now:
        // a tileset is chosen by the files it loads, which is what that drawer already shows.
    }

    /// <summary>Music, time and item memory.</summary>
    private void PlayFields()
    {
        H(Section("Play"));
        H(Choice("Music", header.Music, choices.Music, SetH(v => header with { Music = v })));
        if (ownSong is not null)
        {
            var note = new TextBlock { Text = $"not played: the level has its own song, {ownSong}. Picking another here replaces it.", Margin = new Thickness(LabelWidth + 6, 0, 0, 0),
                                       TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 370, HorizontalAlignment = HorizontalAlignment.Left };
            note.Classes.Add("label");
            H(note);
        }
        H(Choice("Time", header.Time, choices.Time, SetH(v => header with { Time = v })));
        H(Choice("Item memory", header.ItemMemory, LevelOptions.ItemMemory, SetH(v => header with { ItemMemory = v })));
    }

    /// <summary>How the layers scroll.</summary>
    private void ScrollingFields()
    {
        H(Section("Scrolling"));
        H(Choice("Layer 1 vertical", header.ScrollSetting, LevelOptions.VerticalScroll,
                 SetH(v => header with { ScrollSetting = v })));
        H(Choice("Layer 2 rate", entry.Layer2Scroll, choices.Layer2Scroll,
                 SetE(v => entry with { Layer2Scroll = v })));
        // Not the background's real height: it positions the BG so the bottom of the image is on
        // screen when the player reaches the bottom of the level (level_change_other.htm).
        H(Number("BG height (tiles)", entry.BgHeight, 0, 63, SetE(v => entry with { BgHeight = v })));
        // Layer 3's two fields — the priority flag and the entrance's layer 3 option — are the
        // Background tab's "Layer 3 Options", where the result is on screen.
    }

    /// <summary>How Mario arrives, and which way the level runs.</summary>
    private void EntryFields()
    {
        H(Section("Entry"));
        // $141F, read at $00A6A7 and $05DA42: both gate the No-Yoshi intro — Mario dismounting
        // and walking in — which only runs at all on the tilesets DATA_00A625 marks (1,2,5,6,8,D).
        H(Check("Skip level intro", entry.SkipEntranceWalk != 0,
                on => { entry = entry with { SkipEntranceWalk = on ? 1 : 0 }; Refresh(); }));
        // LM's own warning: on in a vertical level, off in a horizontal one, or an entrance
        // lands somewhere that kills the player on arrival (level_change_other.htm).
        H(Check("Vertical entrance positioning", entry.VerticalPositioning != 0,
                on => { entry = entry with { VerticalPositioning = on ? 1 : 0 }; Refresh(); }));
        // $5B's two bits: bit 0 is the level itself, bit 1 the one Nintendo left unused — it was
        // probably meant for a vertical layer 2, and the mixed level modes were never shipped.
        H(Check("Vertical level", (entry.VerticalLevel & 1) != 0,
                SetEBit(() => entry.VerticalLevel, 0, v => entry with { VerticalLevel = v })));
        H(Check("Unknown vertical level", (entry.VerticalLevel & 2) != 0,
                SetEBit(() => entry.VerticalLevel, 1, v => entry with { VerticalLevel = v })));
    }

    /// <summary>The level's UberASM, when the project has it.</summary>
    private void UberFields()
    {
        if (uber is null) return;
        H(Section("UberASM"));
        var names = uber.UberResourceNames;
        var summary = new TextBlock { Width = 370, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var assign = new Button { Content = "Assign patches…" };
        H(Row("Run order", summary));
        H(Row("", assign));
        IReadOnlyList<UberCall> Calls() => editedCalls ?? uber.UberCalls("level", uber.LevelNum);
        void Refresh()
        {
            var skipped = Calls().Where(c => c.Skip).Select(c => c.File).ToHashSet();
            var inherited = uber.UberCalls("level", UberEntry.All).Where(c => !c.Skip && !skipped.Contains(c.File));
            string text = UberAssignmentWindow.Summary(names, inherited.Concat(Calls().Where(c => !c.Skip)));
            summary.Text = text.Length == 0 ? "None" : text;
        }
        Refresh();
        assign.Click += async (_, _) =>
        {
            var editor = new UberAssignmentWindow(uber, "level", uber.LevelNum, fixedCalls: Calls());
            await editor.ShowDialog(this);
            if (editor.Changes?.GetValueOrDefault(uber.LevelNum) is not { } calls) return;
            editedCalls = calls;
            Refresh();
        };
    }

    /// <summary>How sprites spawn.</summary>
    private void SpriteFields()
    {
        H(Section("Sprites"));
        H(Choice("Spawn range", entry.SpriteSpawnRange, LevelOptions.SpriteSpawnRange,
                 SetE(v => entry with { SpriteSpawnRange = v })));
        H(Check("Smart spawn", entry.SmartSpawn != 0,
                on => { entry = entry with { SmartSpawn = on ? 1 : 0 }; Refresh(); }));
    }

    private void Refresh()
    {
        HeaderReadout.Text = "header bytes " + Convert.ToHexString(header.ToBytes());
        EntryReadout.Text = "entrance bytes " + Convert.ToHexString(entry.ToBytes());
    }

    // ---- rows ----
    //
    // One shape for all three: a fixed label column so the controls line up, then the control.
    // Which control a field gets follows what its values ARE — a list of meanings is a list, a
    // single bit is a checkbox, and a number whose values mean only themselves stays a number.

    private const int LabelWidth = 130;

    private static TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text };
        t.Classes.Add("section");
        return t;
    }

    /// <summary>A field whose values have names: the name is the choice, and the value it packs
    /// leads each entry so the ROM byte is still legible.</summary>
    private static Control Choice(string label, int value, IReadOnlyList<string> items, Action<int> set)
    {
        var box = new ComboBox { ItemsSource = items, MinWidth = 320, VerticalAlignment = VerticalAlignment.Center,
                                 ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((s, _) => ItemView(s)) };
        if (label == "Music") ToolTip.SetTip(box, "A song not in the project means the music fades out.");
        // A level on a base that lacks the engine behind a field (LM's level height, say) can
        // hold a value the list has no entry for. Show it empty rather than silently moving it.
        box.SelectedIndex = value < items.Count ? value : -1;
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) set(box.SelectedIndex); };
        return Row(label, box);
    }

    /// <summary>A bounded number that means only itself — a palette index, a screen count.</summary>
    private static Control Number(string label, int value, int min, int max, Action<int> set)
    {
        var box = new NumericUpDown
        {
            Minimum = min, Maximum = max, Value = value, Increment = 1,
            FormatString = "0", Width = 110, VerticalAlignment = VerticalAlignment.Center,
        };
        box.ValueChanged += (_, _) => { if (box.Value is { } d) set((int)d); };
        return Row(label, box);
    }

    /// <summary>A single bit. The box carries its own words and sits in the control column, so
    /// the flags line up with the fields above them.</summary>
    private static Control Check(string label, bool value, Action<bool> set)
    {
        var box = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(LabelWidth + 6, 0, 0, 0) };
        box.IsCheckedChanged += (_, _) => set(box.IsChecked == true);
        return box;
    }

    private static Control Row(string label, Control control)
    {
        var name = new TextBlock { Text = label, Width = LabelWidth };
        name.Classes.Add("label");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(name);
        row.Children.Add(control);
        return row;
    }

    private void OnApply(object? sender, RoutedEventArgs e)
    {
        AppliedHeader = header;
        AppliedEntry = entry;
        AppliedUber = editedCalls;
        AppliedLayer2Objects = layer2Objects;
        Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnRevert(object? sender, RoutedEventArgs e)
    {
        RevertRequested = true;
        Close();
    }
}
