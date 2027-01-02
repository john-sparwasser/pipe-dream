using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace PipeDream.Ui;

/// <summary>
/// The left drawer: which pane it shows (the Tiles bank and lasso, the sprite and object
/// catalogs, the Palette pane, or a canvas mode's own tools) and how wide it is per pane.
/// The Palette pane's controls are wired here too, since it lives in the drawer; its
/// behaviour is in MainWindow.Palette.cs.
/// </summary>
public partial class MainWindow
{
    private TabStrip paletteTabs = null!;
    private DockPanel spritePanel = null!, objectPanel = null!, palettePanel = null!;

    private ListBox spriteList = null!, objectList = null!;
    private CheckBox loadedOnly = null!;
    private TextBlock spFilesLabel = null!;

    /// <summary>The left drawer: the Tiles bank and lasso, the sprite/object tabs, the Palette pane, and the pane sizing.</summary>
    private void WireDrawer()
    {
        WireTileBank();
        FindCatalogs();
        WirePaletteScope();
        WireSwatches();
        KeepAltClicksOffTheMenu();
        WirePicker();
        WireCatalogs();

        drawer.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) OnDrawerVisibilityChanged();
        };

        var bar = this.GetControl<Border>("LevelDrawerBar");
        var insertBar = this.GetControl<StackPanel>("SpriteInsertBar");
        bar.SizeChanged += (_, e) =>
        {
            paletteTabs.Classes.Set("compact", e.NewSize.Width < 380);
            insertBar.Orientation = e.NewSize.Width < 392 ? Avalonia.Layout.Orientation.Vertical : Avalonia.Layout.Orientation.Horizontal;
        };
        ApplyDrawerPane(Pane.Level);
        drawer.AddHandler(PointerWheelChangedEvent, DrawerWheel, RoutingStrategies.Tunnel);
    }

    /// <summary>The Tiles pane: which bank it shows, and what picking or lassoing in it arms.</summary>
    private void WireTileBank()
    {
        bankBox.SelectionChanged += (_, _) =>
        {
            palette.Bank = Math.Max(0, bankBox.SelectedIndex);
            palette.InvalidateVisual();
        };

        var pagesBox = this.GetControl<ToggleButton>("PagesBox");
        pagesBox.IsCheckedChanged += (_, _) =>
        {
            palette.ShowPages = pagesBox.IsChecked == true;
            palette.InvalidateVisual();
        };
        palette.SelectionChanged += (_, tile) =>
        {
            selLabel.Text = $"0x{tile:X4}";
            SetBrush(null, 1, 1);          // picking a tile replaces a grabbed brush
        };
        // A lassoed block in the drawer is a brush like one grabbed from the level.
        palette.BrushPicked += (_, b) =>
        {
            selLabel.Text = $"{b.W}x{b.H} tiles";
            SetBrush(b.Tiles, b.W, b.H);
        };
    }

    /// <summary>The tab strip and the sprite and object catalogs behind it.</summary>
    private void FindCatalogs()
    {
        // ---- drawer tabs: Map16 tiles / sprite catalog / object catalog ----
        paletteTabs = this.GetControl<TabStrip>("PaletteTabs");
        spritePanel = this.GetControl<DockPanel>("SpritePanel");
        objectPanel = this.GetControl<DockPanel>("ObjectPanel");
        spriteList = this.GetControl<ListBox>("SpriteList");
        objectList = this.GetControl<ListBox>("ObjectList");
        loadedOnly = this.GetControl<CheckBox>("LoadedOnly");
        spFilesLabel = this.GetControl<TextBlock>("SpFiles");
    }

    /// <summary>The Palette pane's controls, and whose colours it shows: the level's, or a submap's.</summary>
    private void WirePaletteScope()
    {
        palettePanel = this.GetControl<DockPanel>("PalettePanel");
        paletteLayer3 = this.GetControl<CheckBox>("PaletteLayer3");
        paletteLayer3.PointerEntered += (_, _) => PreviewLayer3Palette(true);
        paletteLayer3.PointerExited += (_, _) => PreviewLayer3Palette(false);
        paletteGrid = this.GetControl<PaletteGridView>("PaletteGrid");
        paletteNote = this.GetControl<TextBlock>("PaletteNote");
        paletteIndex = this.GetControl<TextBlock>("PaletteIndex");
        paletteColor = this.GetControl<TextBlock>("PaletteColor");
        paletteExport = this.GetControl<Button>("PaletteExport");
        paletteImport = this.GetControl<Button>("PaletteImport");
        palScopeTabs = this.GetControl<TabStrip>("PalScopeTabs");
        palSubmapRow = this.GetControl<StackPanel>("PalSubmapRow");
        palSubmap = this.GetControl<ComboBox>("PalSubmap");
        foreach (var name in SubmapNames) palSubmap.Items.Add(name);
        palSubmap.SelectedIndex = 0;
        palSpecialPassed = this.GetControl<CheckBox>("PalSpecialPassed");
        palScopeTabs.SelectionChanged += (_, _) => ApplyPaletteScope();
        palSubmap.SelectionChanged += (_, _) => { if (palettePanel.IsVisible) RefreshPaletteTab(); };
        palSpecialPassed.IsCheckedChanged += (_, _) => { paletteGrid.Select(-1); RefreshPaletteTab(); };
    }

    /// <summary>The swatch grid, and the background colour's own swatch above it.</summary>
    private void WireSwatches()
    {
        paletteGrid.IsEdited = SwatchEdited;
        paletteGrid.IsDisabled = OwSwatchFixed;
        // No hover tip: the footer reads out the swatch under the pointer, and the selected one
        // when the pointer is elsewhere.
        paletteGrid.HoverChanged += (_, i) => { paletteHover = i; ShowPaletteColor(paletteGrid.Selected); };
        paletteGrid.SelectionChanged += (_, i) => { paletteBg.Select(-1); ShowPaletteColor(i); OpenPicker(); };
        // The background colour (CGRAM 0) lives in its own swatch above the grid; selection is
        // still paletteGrid.Selected — the swatch just points it at index 0.
        paletteBg = this.GetControl<PaletteGridView>("PaletteBg");
        paletteGrid.HideFirst = true;
        paletteBg.IsEdited = _ => SwatchEdited(0);
        paletteBg.IsDisabled = _ => OwSwatchFixed(0);
        paletteBg.HoverChanged += (_, i) => { paletteHover = i < 0 ? -1 : 0; ShowPaletteColor(paletteGrid.Selected); };
        // The grid fits the drawer, so the drawer's width is its zoom (splitter or Alt/Cmd+wheel,
        // like every drawer sheet); the lone background swatch above it keeps the same cell size.
        paletteGrid.FitWidth = true;
        paletteGrid.Headers = true;
        paletteBg.Gap = paletteGrid.Gap = 2;
        paletteGrid.FitCols = 16;
        // Line up the background chip with column zero, allowing for its border and padding.
        this.GetControl<StackPanel>("PaletteBgRow").Margin =
            new Thickness(paletteGrid.Margin.Left + paletteGrid.HeaderSize - 3, 8, 8, 0);
        paletteGrid.SizeChanged += (_, _) => { paletteBg.Cell = paletteGrid.Cell; paletteBg.InvalidateMeasure(); };
        paletteBg.SelectionChanged += (_, _) => { paletteGrid.Select(0); ShowPaletteColor(0); OpenPicker(); };
        // Ctrl/Alt/Cmd+click picks a colour up without opening the picker; right-click lays it
        // down, and Alt/Cmd+right-click blends from it to the swatch clicked.
        paletteGrid.CopyGestures = paletteBg.CopyGestures = true;
        paletteGrid.GradientHere += (_, i) => GradientSwatches(i);
        paletteBg.GradientHere += (_, _) => GradientSwatches(0);
        paletteGrid.QuietSelect += (_, i) => { paletteBg.Select(-1); ShowPaletteColor(i); };
        paletteBg.QuietSelect += (_, _) => { paletteGrid.Select(0); ShowPaletteColor(0); };
        paletteGrid.CopyHere += (_, i) => CopySwatch(i);
        paletteBg.CopyHere += (_, _) => CopySwatch(0);
    }

    /// <summary>
    /// Avalonia opens the main menu when Alt is let go unless another KEY went down while it
    /// was held — a click does not count, so every Alt+click on a swatch left the menu bar
    /// holding the keyboard (seen in the app on Windows). Undo that, for these clicks only:
    /// Alt on its own still opens the menu. The close is posted rather than done in place, so
    /// it lands after Avalonia's own Alt-up handler whichever of the two runs first.
    /// </summary>
    private void KeepAltClicksOffTheMenu()
    {
        bool altSwatchClick = false;
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if ((e.KeyModifiers & KeyModifiers.Alt) != 0 && e.Source is PaletteGridView { CopyGestures: true })
                altSwatchClick = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key is not (Key.LeftAlt or Key.RightAlt) || !altSwatchClick) return;
            altSwatchClick = false;
            Dispatcher.UIThread.Post(() =>
            {
                this.GetControl<Menu>("MainMenu").Close();
                paletteGrid.Focus();
            });
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>The colour picker, and the undo stroke that lasts as long as it is open.</summary>
    private void WirePicker()
    {
        picker.ColorChanged += (_, c) => OnPickerColor(c);
        picker.Confirmed += (_, _) => pickerFlyout.Hide();     // the Closed handler below ends the stroke
        pickerFlyout.Content = picker;
        // The open picker IS the undo boundary, as it was in the ImGui editor: everything done
        // between opening and dismissing it is one entry, however many colours the drag crossed.
        // Park the animation on phase 0 for the stroke: a live recolour only recomposes the phase
        // ON SCREEN, and phase 0 is the one the session reads a colour back from — animating
        // through the drag would recolour a phase and then show three that still hold the old
        // colour. The timer holds still until the picker closes (see SetAnimating).
        pickerFlyout.Opened += (_, _) => { SetPhase(0); session.BeginPaletteStroke(); };
        pickerFlyout.Closed += (_, _) =>
        {
            session.EndPaletteStroke();
            AdoptSession();                // the phases and sheets the live drag skipped
            if (PaletteScopeOverworld) RepaintOverworld();
        };
    }

    /// <summary>The tabs, and what picking in the sprite and object catalogs arms on the canvas.</summary>
    private void WireCatalogs()
    {
        paletteTabs.SelectionChanged += (_, _) => OnPaletteTab();
        loadedOnly.IsCheckedChanged += (_, _) => ApplySpriteFilter();
        WireSpriteControls();
        objectList.SelectionChanged += (_, _) =>
        {
            if (objectList.SelectedItem is not CatalogRow it) { canvas.CatalogObject = -1; return; }
            canvas.CatalogObject = it.Number;
            canvas.InvalidateVisual();
        };
    }

    // ---- drawer tabs ----

    /// <summary>
    /// The drawer tab and the canvas edit mode are two views of ONE thing, as in the ImGui
    /// editor: the Sprites tab means you are editing sprites, Map16 and Objects mean you are
    /// editing layer 1. Picking a tab therefore switches the mode (and drops the selection that
    /// belonged to the old one), which is why Esc also moves the tab.
    /// </summary>
    private void OnPaletteTab()
    {
        var want = paletteTabs.SelectedIndex switch
        {
            1 => LevelView.EditMode.Sprites,
            0 or 2 => LevelView.EditMode.Objects,
            _ => canvas.Mode,
        };
        if (canvas.Mode != want)
        {
            canvas.Mode = want;
            edit?.Selection.Clear();
            canvas.Sprites?.Selection.Clear();
            canvas.InvalidateVisual();
        }
        RefreshDrawer();
    }

    /// <summary>
    /// Show whichever drawer content the current state calls for. Two things decide it: the
    /// CANVAS mode (Map16 editing always feeds from the 8x8 GFX picker, whatever tab is
    /// selected) and otherwise the drawer tab. One method for both, because splitting the
    /// decision across the tab handler and the mode handler is how a panel ends up visible in
    /// a mode that cannot use it.
    /// </summary>
    private void RefreshDrawer()
    {
        bool map16Mode = modeMap16.IsChecked == true;
        bool gfxMode = modeGfx.IsChecked == true;
        bool animMode = modeAnim.IsChecked == true;
        bool bgMode = modeBg.IsChecked == true;
        bool owMode = modeOverworld.IsChecked == true;
        bool paletteMode = modePalette.IsChecked == true;
        bool modal = map16Mode || gfxMode || animMode || bgMode || owMode || paletteMode;   // a canvas mode owning the drawer
        int tab = modal ? -1 : Math.Max(0, paletteTabs.SelectedIndex);

        // The tabs choose what the drawer shows FOR THE LEVEL. Map16 and GFX modes own the
        // drawer outright, so a tab strip whose every option is inert only invites a click that
        // does nothing.
        paletteTabs.IsVisible = !modal;
        ShowLevelTools(!modal);

        this.GetControl<DockPanel>("TilesPanel").IsVisible = tab == 0;
        this.GetControl<DockPanel>("ChrPanel").IsVisible = map16Mode;
        gfxToolPanel.IsVisible = gfxMode;
        animToolPanel.IsVisible = animMode;
        bgToolPanel.IsVisible = bgMode;
        owToolPanel.IsVisible = owMode;
        animPaletteBar.IsVisible = animMode;    // its gutter palette, like the Map16 and GFX ones
        gfxPaletteBar.IsVisible = gfxMode;      // canvas-side, but the same mode decides it
        m16PaletteBar.IsVisible = map16Mode;    // its opposite number, same gutter
        bgPaletteBar.IsVisible = bgMode;        // four swatches wide there, not sixteen
        spritePanel.IsVisible = tab == 1;
        objectPanel.IsVisible = tab == 2;
        palettePanel.IsVisible = paletteMode;
        if (spritePanel.IsVisible) EnsureSpriteCatalog();
        RefreshSpriteSelection();
        if (objectPanel.IsVisible) EnsureObjectCatalog();
        if (palettePanel.IsVisible) RefreshPaletteTab();
    }

    /// <summary>Sprite thumbnails are drawn with THIS level's SP GFX and palette, so the catalog
    /// belongs to the level; the session decides when it is stale.</summary>
    private void EnsureSpriteCatalog()
    {
        // SpriteCatalog() rebuilds only when the session dropped its list, so asking it is what
        // detects staleness: the same list back means the rows are still good.
        var (items, files) = session.SpriteCatalog();
        if (spriteCatalog is not null && ReferenceEquals(items, spriteCatalogSource)
            && spriteList.ItemsSource is not null) return;
        spriteCatalogSource = items;
        spriteCatalog = CatalogRow.Wrap(items);
        spFilesLabel.Text = $"SP {string.Join(" ", files.Select(f => f.ToString("X2")))}";
        ApplySpriteFilter();
    }

    private void ApplySpriteFilter()
    {
        if (spriteCatalog is null) return;
        int armed = canvas.CatalogSprite;
        var armedData = canvas.CatalogSpriteData;
        // A hidden GFX row stays armed, but a sprite ignored in Debug must stop placing.
        if (armed >= 0 && armedData.Extra < 2 && session.SpriteIgnored(armed)) armed = -1;
        var preset = spriteList.SelectedItem as CatalogRow;
        spriteList.ItemsSource = loadedOnly.IsChecked == true
            ? spriteCatalog.Where(i => i.Loaded).ToList() : spriteCatalog;
        // Vanilla names can change in Debug. Only custom sprites need a label to distinguish
        // multiple entries for the same slot and extra bits.
        spriteList.SelectedItem = spriteList.ItemsSource!.Cast<CatalogRow>()
            .FirstOrDefault(i => i.Number == armed && i.Item.Extra == (preset?.Item.Extra ?? armedData.Extra)
                              && (preset is null || i.Label == preset.Label));
        ArmSprite(armed, armedData.Extra, armedData.Bytes);
    }

    /// <summary>Object thumbnails come from running the object engine once per object number,
    /// which is slow enough to be worth doing only on the first view of the tab. The session
    /// caches them per TILESET — the same footprint renders identically in every level using it.</summary>
    private void EnsureObjectCatalog()
    {
        if (objectCatalog is not null && objectCatalogTileset == session.Tileset) return;
        var items = session.ObjectCatalog();
        if (items.Count == 0) return;
        objectCatalog = CatalogRow.Wrap(items);
        objectCatalogTileset = session.Tileset;
        objectList.ItemsSource = objectCatalog;
    }

    private List<CatalogRow>? spriteCatalog, objectCatalog;
    /// <summary>The session list the sprite rows were wrapped from. The session drops its list
    /// whenever the level, its GFX or its palette change; the rows here have to follow it, or
    /// the list box (emptied on every adopt) is never refilled.</summary>
    private IReadOnlyList<CatalogItem>? spriteCatalogSource;
    private int objectCatalogTileset = -1;

    // ---- drawer width, per pane ----

    /// <summary>Point the drawer at a pane: bank the width the outgoing one was left at, then take
    /// the incoming one's — its own remembered width, or what its content needs the first time.
    /// Re-running it for the CURRENT pane is how a content resize (the Map16 tile zoom) re-floors
    /// the drawer without discarding a splitter drag.</summary>
    private void ApplyDrawerPane(Pane pane)
    {
        var col = split.ColumnDefinitions[0];
        if (col.Width.IsAbsolute && col.Width.Value > 0) drawerWidths[drawerPane] = col.Width.Value;
        drawerPane = pane;
        if (drawer.IsVisible) SizeDrawer();
    }

    /// <summary>Hiding the drawer has to collapse its grid column too, or the canvas keeps
    /// its old width and the space just goes blank. Driven off the visibility property rather
    /// than the menu handler, so any caller gets the same behaviour — the width the user
    /// dragged the splitter to is remembered and restored.</summary>
    private void OnDrawerVisibilityChanged()
    {
        var cols = split.ColumnDefinitions;
        this.GetControl<GridSplitter>("Splitter").IsVisible = drawer.IsVisible;
        if (drawer.IsVisible)
        {
            SizeDrawer();
            cols[1].Width = GridLength.Auto;   // 1px: see the GridSplitter style
        }
        else
        {
            if (cols[0].Width.IsAbsolute && cols[0].Width.Value > 0)
                drawerWidths[drawerPane] = cols[0].Width.Value;
            cols[0].MinWidth = 0;
            cols[0].Width = new GridLength(0);
            cols[1].Width = new GridLength(0);
        }
        split.InvalidateMeasure();
    }

    private void SizeDrawer()
    {
        var col = split.ColumnDefinitions[0];
        (col.MinWidth, col.MaxWidth) = DrawerRange(drawerPane);
        double width = drawerWidths.GetValueOrDefault(drawerPane, NaturalDrawerWidth(drawerPane));
        col.Width = new GridLength(Math.Clamp(width, col.MinWidth, col.MaxWidth));
    }

    /// <summary>Which thing the drawer is holding. Not the same as the canvas mode by accident —
    /// each mode's drawer shows different content, and they are nowhere near the same width.</summary>
    private enum Pane { Level, Map16, Graphics, Background, Animations, Overworld }

    private Pane drawerPane = Pane.Level;

    /// <summary>Where each pane was last left. Absent = never seen, so it opens at its content
    /// width; a splitter drag is remembered per pane rather than dragging all three.</summary>
    private readonly Dictionary<Pane, double> drawerWidths = [];

    /// <summary>
    /// Chrome around the palette content inside the drawer: the drawer's right border plus
    /// the scroll viewer's vertical scrollbar, which is always present because the sheet is
    /// 512 rows tall. Without allowing for it the scrollbar sits ON the last tile column.
    /// </summary>
    private const double DrawerChrome = 1 + 18;

    /// <summary>A GFX bin card is its sheet at 2x (a GFX file is 128 pixels across) plus the card's
    /// padding and border and the list's margin.</summary>
    private const double GfxBinCardWidth = 128 * 2 + 8 * 2 + 1 * 2 + 10 * 2;

    /// <summary>The Map16 drawer's CHR grid sizes its tiles to whatever width it is given, so the
    /// control row above it is the only thing with a width of its own — it sets the floor.</summary>
    private const double Map16BarWidth = 300;
    /// <summary>The Overworld drawer's five tabs at their 82px minimum, Paths &amp; Levels taking
    /// two, six apart, in a bar padded ten each side — the drawer can never be narrower than its
    /// own header.</summary>
    private const double OwTabsWidth = 6 * 82 + 5 * 6 + 2 * 10;

    /// <summary>What a pane's content actually needs: a whole Map16 tile row, the CHR grid's
    /// control row, or an uncut GFX bin card. The two CANVAS-mode panes open at the same width —
    /// the bin card needs less than the Map16 row, and two modes opening at different widths make
    /// the splitter jump as you switch between them.</summary>
    private double NaturalDrawerWidth(Pane pane) => DrawerChrome + pane switch
    {
        Pane.Map16 => Map16BarWidth,
        Pane.Graphics => Math.Max(GfxBinCardWidth, Map16BarWidth),
        Pane.Animations => Math.Max(GfxBinCardWidth, Map16BarWidth),
        Pane.Background => Map16BarWidth,      // a whole BG Map16 row, like the Map16 drawer
        Pane.Overworld => OwTabsWidth,         // the tabs across, wider than a tile row
        _ => Map16PaletteView.ContentWidth(Map16PaletteView.DefaultZoom),
    };

    /// <summary>The widest the drawer goes for a sheet that fits its width: a Map16 row at its
    /// largest tile size (the CHR grid, half as wide at 1x, reaches 12x in the same room).</summary>
    private static readonly double DrawerCeiling = DrawerChrome + Map16PaletteView.ContentWidth(Map16PaletteView.MaxZoom);

    /// <summary>How far the splitter may go for a pane. The panes whose content FITS the drawer —
    /// the level's Tiles picker, the Map16 editor's CHR grid, the background's Map16 sheet, the GFX
    /// bin cards' stretched previews — have a range, because for them the width is the zoom: the
    /// ends are the smallest and largest worth having. Level and Background floor at 1x tiles; the
    /// Map16 pane floors at its control row, which is wider; Graphics at a 2x bin card. The
    /// Animations pane floors at its content and has no ceiling.</summary>
    private (double Min, double Max) DrawerRange(Pane pane) => pane switch
    {
        Pane.Level or Pane.Background => (DrawerChrome + Map16PaletteView.ContentWidth(Map16PaletteView.MinZoom), DrawerCeiling),
        Pane.Map16 or Pane.Graphics or Pane.Overworld => (NaturalDrawerWidth(pane), DrawerCeiling),
        _ => (NaturalDrawerWidth(pane), double.PositiveInfinity),
    };

    private double drawerWheel;   // fractional wheel not yet spent: a trackpad sends a notch in pieces

    /// <summary>Alt/Cmd+wheel anywhere over the drawer zooms its sheet — by resizing the drawer,
    /// since every sheet that zooms here fits its width (the splitter is the same control). One
    /// notch is half a Map16 tile scale of width, inside the pane's range and short of three
    /// quarters of the window so the canvas is never squeezed out. Tunnelling on the drawer so the
    /// chord is taken before the sheet's scroll viewer spends it; a pane without a range (the
    /// animations) has nothing that grows, so there the wheel is left alone.</summary>
    private void DrawerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!Hotkeys.AltOrCmd(e.KeyModifiers)) return;
        if (double.IsPositiveInfinity(DrawerRange(drawerPane).Max)) return;
        e.Handled = true;
        drawerWheel += e.Delta.Y;
        int notches = (int)drawerWheel;
        drawerWheel -= notches;
        if (notches == 0) return;

        double delta = Math.Sign(notches) * Map16PaletteView.ZoomStep * Map16Layout.Cols * 16;
        if (sender is Window window)
        {
            window.Width = Math.Clamp(window.Bounds.Width + delta, window.MinWidth, window.MaxWidth);
            return;
        }

        var col = split.ColumnDefinitions[0];
        double max = Math.Min(col.MaxWidth, split.Bounds.Width * 0.75);
        col.Width = new GridLength(Math.Clamp(col.Width.Value + delta, col.MinWidth, Math.Max(col.MinWidth, max)));
    }

    // Graphics bins and animation slots are selected by clicking anywhere on the card.
    private Border SlotCard(string id, string title, bool open, Control? preview, Control? kind = null)
    {
        var head = new DockPanel { LastChildFill = true };
        head.Children.Add(new TextBlock
        {
            Text = $"[{id}]", Classes = { "mono" }, FontWeight = FontWeight.SemiBold,
            Foreground = (IBrush)this.FindResource(open ? "TextBrush" : "TextDimBrush")!,
            Margin = new Thickness(0, 0, 8, 0),
        });
        if (kind is not null)
        {
            kind.Margin = new Thickness(0, 0, 6, 0);
            head.Children.Add(kind);
        }
        var label = new TextBlock
        {
            Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        ToolTip.SetTip(label, title);
        head.Children.Add(label);

        var block = new StackPanel();
        block.Children.Add(new Border
        {
            Child = head, Padding = new Thickness(10, 6),
            Background = (IBrush)this.FindResource(open ? "SelectedRowBrush" : "SurfaceBrush")!,
            CornerRadius = preview is null ? new CornerRadius(5) : new CornerRadius(5, 5, 0, 0),
        });
        if (preview is not null) block.Children.Add(preview);

        // Keep the border width fixed so selection never shifts the sheet. A transparent
        // background keeps the space around a small preview clickable.
        return new Border
        {
            Child = block, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            BorderBrush = open ? UiColors.Accent : this.FindResource("BorderBrush") as IBrush,
            Background = open ? this.FindResource("RaisedBrush") as IBrush : Brushes.Transparent,
            Cursor = UiCursors.Hand,
        };
    }
}
