using Avalonia.Media;

namespace PipeDream.Ui;

/// <summary>
/// Colours for the CODE-DRAWN overlays — selection rings, rubber bands, brush outlines.
///
/// The canvases render with a DrawingContext rather than styled controls, so they cannot pick
/// up Theme.axaml's brushes through styling. Keeping the values here, mirroring that file,
/// means the artwork's chrome and the window's chrome stay one palette instead of drifting
/// apart every time one of them is adjusted.
/// </summary>
internal static class UiColors
{
    /// <summary>A composed pixel (0xAABBGGRR, little-endian RGBA) as a named Avalonia colour.
    /// Opaque: every path that hands us one is drawing a palette entry, where alpha means
    /// "index 0" rather than a blend.</summary>
    public static Color FromRgba(uint v)
        => Color.FromRgb((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));

    /// <summary>"What is active" — matches AccentColor in Theme.axaml.</summary>
    public static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#2E7FD4"));
    /// <summary>The fill under <see cref="Overlay.Armed"/> — the accent, mostly transparent.</summary>
    public static readonly IBrush ArmedHalo = new SolidColorBrush(Color.FromArgb(0x70, 0x2E, 0x7F, 0xD4));

    /// <summary>Selection rings on the canvas: a brighter cyan so they read against artwork.</summary>
    public static readonly IBrush Selection = new SolidColorBrush(Color.Parse("#4FC1E9"));

    /// <summary>A live rubber band, before it settles into a selection.</summary>
    public static readonly IBrush Band = new SolidColorBrush(Color.Parse("#7FD4F5"));

    /// <summary>The cell under the pointer: a wash that LIGHTENS what is already there rather
    /// than an outline around it. Hover is the one piece of chrome that says "this one" without
    /// the user having done anything yet, so it stays quieter than a band or a selection —
    /// and on pixel art an empty ring reads as a box drawn ON the map, while a tint reads as
    /// the map itself lighting up.</summary>
    public static readonly IBrush HoverFill = new SolidColorBrush(Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF));

    /// <summary>Grabbing tiles rather than selecting — deliberately a different hue, because
    /// the two gestures look identical otherwise and do very different things.</summary>
    public static readonly IBrush Grab = new SolidColorBrush(Color.Parse("#5FD08A"));

    /// <summary>Where a stamp would land.</summary>
    public static readonly IBrush Brush = new SolidColorBrush(Color.Parse("#8FD0FF"));

    /// <summary>Translucent fill under a selection ring.</summary>
    public static readonly IBrush SelectionFill = new SolidColorBrush(Color.FromArgb(0x50, 0x4F, 0xC1, 0xE9));

    /// <summary>Outline around the colour picker's square and hue strip — matches BorderColor
    /// in Theme.axaml, which the picker cannot reach because it draws itself.</summary>
    public static readonly IBrush PickerEdge = new SolidColorBrush(Color.Parse("#26262B"));

    /// <summary>Sprites highlight in their own hue: they overlap objects constantly, and one
    /// colour for both would make a sprite selection unreadable over a selected object.</summary>
    public static readonly IBrush Sprite = new SolidColorBrush(Color.Parse("#6FE0C0"));
    public static readonly IBrush SpriteFill = new SolidColorBrush(Color.FromArgb(0x30, 0x6F, 0xE0, 0xC0));

    /// <summary>Lunar Magic's overworld path colours, translucent so the land reads through:
    /// green walks, dark climbs (with rungs drawn over), blue swims, red exits to another map.</summary>
    public static readonly IBrush PathWalk = new SolidColorBrush(Color.FromArgb(0x90, 0x40, 0xD0, 0x40));
    public static readonly IBrush PathClimb = new SolidColorBrush(Color.FromArgb(0x70, 0x20, 0x20, 0x20));
    public static readonly IBrush PathSwim = new SolidColorBrush(Color.FromArgb(0x90, 0x40, 0x90, 0xFF));
    public static readonly IBrush PathExit = new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0x40, 0x40));
    /// <summary>The corner tag on a Map16 tile with a custom block's code behind it.</summary>
    public static readonly IBrush CustomBlock = new SolidColorBrush(Color.Parse("#E8A33A"));
    /// <summary>Badge fills for the overworld's numbers: the event a level fires, a warp's
    /// index, and the red of a destination nothing leads back from.</summary>
    public static readonly IBrush EventBadge = new SolidColorBrush(Color.FromArgb(0xD0, 0x6A, 0x3D, 0x9E));
    public static readonly IBrush EventFill = new SolidColorBrush(Color.FromArgb(0x60, 0x9A, 0x6A, 0xD8));
    public static readonly IBrush WarpBadge = new SolidColorBrush(Color.FromArgb(0xD0, 0x1C, 0x7A, 0x74));
    /// <summary>The Areas view: a frame and a name over each part of the overworld canvas. Amber,
    /// because it annotates rather than selects and must not read as either.</summary>
    public static readonly IBrush AreaLabel = new SolidColorBrush(Color.FromArgb(0xE0, 0xE0, 0x9A, 0x2A));

    // The camera view. Deep red for the frame: it is the one annotation that means "this is the
    // edge of what the player can see", and red is the only hue in here that is not already
    // saying something else about the tiles under it. The bands inside are cooler and fainter,
    // because they are what the frame contains rather than another thing drawn on the level.
    public static readonly IBrush CameraEdge = new SolidColorBrush(Color.FromArgb(0xE8, 0xB4, 0x1E, 0x1E));
    public static readonly IBrush CameraBand = new SolidColorBrush(Color.FromArgb(0xB0, 0x7F, 0xD4, 0xF5));
    public static readonly IBrush CameraBandFill = new SolidColorBrush(Color.FromArgb(0x22, 0x7F, 0xD4, 0xF5));
    // The vertical band is the one that crosses the level's own ground, where a pale tint
    // disappeared into the tiles: deeper and stronger, with an edge of its own rather than the
    // blue one, so it reads as a green band and not as a wash.
    public static readonly IBrush CameraBandFlat = new SolidColorBrush(Color.FromArgb(0xC0, 0x2E, 0xA8, 0x60));
    public static readonly IBrush CameraBandFillFlat = new SolidColorBrush(Color.FromArgb(0x46, 0x2E, 0xA8, 0x60));
    // The L/R look-ahead pair, which only apply while a shoulder button is held: present, but
    // not competing with the two bands that describe ordinary running.
    public static readonly IBrush CameraBandFaint = new SolidColorBrush(Color.FromArgb(0x60, 0x7F, 0xD4, 0xF5));
    public static readonly IBrush CameraBandFillFaint = new SolidColorBrush(Color.FromArgb(0x12, 0x7F, 0xD4, 0xF5));
    /// <summary>While a link is armed: every tile it can land on, lit in the warp badges' own
    /// teal so the two read as the same subject, and the tile it comes from, brighter.</summary>
    public static readonly IBrush LinkTarget = new SolidColorBrush(Color.FromArgb(0x9C, 0x2E, 0xC4, 0xB6));
    public static readonly IBrush LinkSource = new SolidColorBrush(Color.FromArgb(0xB0, 0x5A, 0xE8, 0xDA));
    public static readonly IBrush WarpOneWay = new SolidColorBrush(Color.FromArgb(0xD0, 0xB0, 0x20, 0x20));
    /// <summary>The pill that opens a level tile's settings, on the tile the pointer is over,
    /// and the brighter blue it wears once the pointer is ON it. Both are stated because a
    /// button's own Background loses to the theme's hover style, which would leave it clear
    /// over the map — the one place a button must never look like a hole.</summary>
    public static readonly IBrush EditBadge = new SolidColorBrush(Color.FromArgb(0xE8, 0x1F, 0x6F, 0xB2));
    public static readonly IBrush EditBadgeHover = new SolidColorBrush(Color.FromArgb(0xFF, 0x2F, 0x8C, 0xDC));
    public static readonly IBrush EditBadgePressed = new SolidColorBrush(Color.FromArgb(0xFF, 0x17, 0x59, 0x92));

    /// <summary>The desk behind the level — dark grey with lighter diamonds, the ImGui
    /// editor's DrawDeskBackdrop (0xFF101010 under 0xFF1B1B1B diamonds, half-diagonal 16px,
    /// centres every 32px). A tiled brush from one 32x32 bitmap rather than per-diamond
    /// geometry: the pattern is fixed in SCREEN pixels, so one tile covers any zoom.</summary>
    public static IBrush DeskPattern => desk ??= MakeDesk();
    private static IBrush? desk;

    /// <summary>The tile's pixels, separate from the bitmap so the geometry is testable —
    /// a headless WriteableBitmap cannot be read back.</summary>
    internal static uint[] DeskTile()
    {
        const uint baseC = 0xFF101010u, diamond = 0xFF1B1B1Bu;   // packed RGBA, as composition uses
        var px = new uint[32 * 32];
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
                px[y * 32 + x] = Math.Abs(x - 16) + Math.Abs(y - 16) <= 16 ? diamond : baseC;
        return px;
    }

    private static IBrush MakeDesk()
        => new ImageBrush(LevelBitmap.FromPixels(DeskTile(), 32, 32))
        {
            TileMode = TileMode.Tile,
            DestinationRect = new Avalonia.RelativeRect(0, 0, 32, 32, Avalonia.RelativeUnit.Absolute),
        };
}
