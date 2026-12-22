using Avalonia;
using Avalonia.Input;
using Avalonia.Media;

namespace PipeDream.Ui;

/// <summary>
/// The exits and entrances overlays: what they show, where their badges are, the presses and hovers
/// they take before the layer underneath does, and how they draw. The rest of the canvas is in
/// LevelView.cs.
/// </summary>
public partial class LevelView
{
    /// <summary>The exits and entrances overlays. Drawn OVER whichever layer is being edited
    /// rather than replacing it: a press goes to an overlay only when it lands on one of the
    /// overlay's own controls, and everywhere else edits the level as usual.</summary>
    public bool ShowExits { get; set; }
    public bool ShowEntrances { get; set; }

    /// <summary>Screen exits to draw when <see cref="ShowExits"/>: which screen leads where.
    /// The view only paints and hit-tests them — the table itself lives in the level stream, and
    /// the host writes it.</summary>
    public IReadOnlyList<(int Screen, int Dest, bool LmForm)> Exits { get; set; } = [];

    /// <summary>A screen's edit button was clicked. The argument is the screen number, whether
    /// or not it already has an exit.</summary>
    public event EventHandler<int>? ExitScreenClicked;

    /// <summary>The destination BADGE was clicked, rather than the screen behind it — go to
    /// where this exit leads instead of editing it. The argument is the screen number; what it
    /// leads to is the host's to resolve, since a secondary exit's destination is an entrance
    /// index and only the session can read that record.</summary>
    public event EventHandler<int>? ExitBadgeClicked;

    /// <summary>Where each badge was last drawn, for hit-testing. Rebuilt every render — the
    /// badges move with the scroll and the zoom, so anything cached across frames would send
    /// clicks to the level number that used to be under the cursor.</summary>
    private readonly List<(Rect Box, int Screen)> badges = [];

    /// <summary>Where the badges were last drawn. Exposed so a test can aim at one rather than
    /// re-deriving the layout arithmetic and testing its own copy of it.</summary>
    internal IReadOnlyList<(Rect Box, int Screen)> Badges => badges;

    /// <summary>The hovered screen's edit button, where it was last drawn. One at a time: a
    /// button on every screen would bury the level under chrome.</summary>
    internal (Rect Box, int Screen)? ExitEditButton { get; private set; }

    /// <summary>The entrances to draw when <see cref="ShowEntrances"/> — where this level
    /// puts Mario. Positions are level pixels; the host resolves them from the records.</summary>
    public IReadOnlyList<LevelEntrance> Entrances { get; set; } = [];

    /// <summary>An entrance was dragged to a level-pixel position. It will not land exactly
    /// there — the ROM stores a screen and two indices — so the host snaps it and hands back a
    /// refreshed list.</summary>
    public event EventHandler<(EntranceKind Kind, int Index, int X, int Y)>? EntranceMoved;

    /// <summary>Which entrance is under the cursor, and the grab offset while dragging one.</summary>
    private (LevelEntrance E, Point Grab)? dragEntrance;

    /// <summary>The marker the cursor is over (or whose edit badge it is over). Hovering is what
    /// makes the badge appear: the settings behind an entrance are a dialog's worth, and a
    /// button on every marker all the time would bury the level under chrome.</summary>
    private LevelEntrance? hoverEntrance;
    private readonly List<(Rect Box, LevelEntrance E)> editBadges = [];
    private readonly List<(Rect Box, LevelEntrance E)> labelBoxes = [];      // the label pill keeps the hover alive on the way to the badge
    internal IReadOnlyList<(Rect Box, LevelEntrance E)> EditBadges => editBadges;

    /// <summary>The hovered marker's edit badge was clicked, or the marker double-clicked: open
    /// that entrance's settings.</summary>
    public event EventHandler<LevelEntrance>? EntranceEditRequested;

    private LevelEntrance? EditBadgeAt(Point p)
    {
        foreach (var (box, e) in editBadges) if (box.Contains(p)) return e;
        return null;
    }

    private LevelEntrance? LabelAt(Point p)
    {
        foreach (var (box, e) in labelBoxes) if (box.Contains(p)) return e;
        return null;
    }

    /// <summary>Big Mario standing, out of the ROM's own player graphics (16x32 RGBA, see
    /// <see cref="PlayerGfx"/>); null falls back to the drawn cap.</summary>
    public IImage? MarioIcon { get; set; }

    /// <summary>The entrance position IS Mario's top-left as the game draws him big: a 16x32 box
    /// in level pixels, so the marker is the cell he stands in and the one above it.</summary>
    private Rect MarkerRect(LevelEntrance e, double z)
        => new(e.X * z - Origin.X, e.Y * z - Origin.Y, 16 * z, 32 * z);

    private LevelEntrance? EntranceAt(Point p, double z)
    {
        for (int i = Entrances.Count - 1; i >= 0; i--)          // topmost first
            if (MarkerRect(Entrances[i], z).Contains(p)) return Entrances[i];
        return null;
    }

    private int? BadgeAt(Point p)
    {
        foreach (var (box, screen) in badges) if (box.Contains(p)) return screen;
        return null;
    }

    /// <summary>Exits overlay: the hovered screen's edit button opens its exit; the badge on a
    /// screen with one follows it. False when the press is on neither.</summary>
    private bool PressExit(PointerPressedEventArgs e)
    {
        if (!ShowExits) return false;
        var p = e.GetPosition(this);
        if (ExitEditButton is { } b && b.Box.Contains(p)) ExitScreenClicked?.Invoke(this, b.Screen);
        else if (BadgeAt(p) is { } dest) ExitBadgeClicked?.Invoke(this, dest);
        else return false;
        e.Handled = true;
        return true;
    }

    /// <summary>Entrances overlay: a press on a marker picks it up (double-click edits it), one
    /// on its edit badge edits it. False when the press is on neither.</summary>
    private bool PressEntrance(PointerPressedEventArgs e)
    {
        if (!ShowEntrances) return false;
        var p = e.GetPosition(this);
        if (EditBadgeAt(p) is { } badge)
            EntranceEditRequested?.Invoke(this, badge);
        else if (EntranceAt(p, Zoom) is { } hit)
        {
            if (e.ClickCount == 2) EntranceEditRequested?.Invoke(this, hit);
            else
            {
                dragEntrance = (hit, p - new Point(hit.X * Zoom - Origin.X, hit.Y * Zoom - Origin.Y));
                e.Pointer.Capture(this);
            }
        }
        else return false;
        e.Handled = true;
        return true;
    }

    /// <summary>Entrances overlay: tracks the hovered marker (which shows its edit badge) and
    /// sets the hand over a badge, the move cursor over a marker. True when it set a cursor.</summary>
    private bool HoverEntrances(Point p)
    {
        if (!ShowEntrances) return false;
        var badge = EditBadgeAt(p);
        var over = EntranceAt(p, Zoom);
        var hov = over ?? badge ?? LabelAt(p);
        if (hov != hoverEntrance) { hoverEntrance = hov; InvalidateVisual(); }
        if (badge is not null) Cursor = UiCursors.Hand;
        else if (over is not null) Cursor = UiCursors.Move;
        else return false;
        return true;
    }

    /// <summary>Exits overlay: the badges and the edit button are links, so they say so under
    /// the cursor. True when it set one.</summary>
    private bool HoverExits(Point p)
    {
        if (!ShowExits) return false;
        bool onButton = ExitEditButton is { } b && b.Box.Contains(p);
        if (!onButton && BadgeAt(p) is null) return false;
        Cursor = UiCursors.Hand;
        return true;
    }

    /// <summary>An entrance drag. It PREVIEWS by moving the marker: the drop snaps to what the
    /// ROM can store, and seeing that happen is how the 8x16 grid explains itself.</summary>
    private void DragEntrance(PointerEventArgs e)
    {
        if (dragEntrance is not { } d) return;
        Cursor = UiCursors.Move;
        var at = e.GetPosition(this) - d.Grab;
        static int Snap(double v) => (int)Math.Round(v / 16) * 16;    // the 16px cell Mario lands in
        dragEntrance = (d.E with { X = Snap((at.X + Origin.X) / Zoom), Y = Snap((at.Y + Origin.Y) / Zoom) },
                        d.Grab);
        InvalidateVisual();
    }

    /// <summary>The screen's own rectangle, in cells: a full-height column of the level (a
    /// full-width band, in a vertical level).</summary>
    private Rect ScreenRect(int screen, double z)
    {
        int cols = (Source?.PxW ?? 0) / 16, rows = (Source?.PxH ?? 0) / 16;
        return Vertical
            ? CellRect(0, screen * 16, cols, Math.Min(16, rows - screen * 16), z)
            : CellRect(screen * 16, 0, Math.Min(16, cols - screen * 16), rows, z);
    }

    /// <summary>
    /// The exits overlay: a small door badge at the top of every screen that HAS an exit, naming
    /// where it leads (click it to go there), and on the screen under the cursor an edit button
    /// in its top-right corner that opens that screen's exit. Small and corner-bound on purpose:
    /// the layer underneath is still being edited, so the overlay must not cover it.
    /// </summary>
    private void DrawExits(DrawingContext ctx, double z)
    {
        badges.Clear();
        ExitEditButton = null;
        if (Source is not { HasImages: true }) return;

        const double size = 11, pad = 5, icon = 12, h = 18;
        // Badge and button keep to the part of their screen that is in VIEW: a screen is wider
        // than many viewports, and a corner scrolled out of sight takes its button with it.
        var vis = PixelBlit.Visible(this);
        Rect InView(Rect screen, double w, bool right)
        {
            double x = right ? Math.Min(screen.Right, vis.Right) - w - 6 : Math.Max(screen.X, vis.X) + 6;
            return new Rect(Math.Clamp(x, screen.X + 6, Math.Max(screen.X + 6, screen.Right - w - 6)),
                            Math.Max(screen.Top, vis.Top) + 6, w, h);
        }
        foreach (var (screen, dest, lm) in Exits)
        {
            var r = ScreenRect(screen, z);
            if (r.Width <= 0) continue;
            // Two digits for a byte, three once the destination carries its ninth bit — the
            // badge should read as the level number the user typed.
            var text = Overlay.Text(lm ? $"{dest:X4}" : dest > 0xFF ? $"{dest:X3}" : $"{dest:X2}", size);
            // Anchored to the screen, not the viewport: the badge names THIS screen, and one that
            // floated would name whichever is scrolled into view.
            var box = InView(r, pad + icon + 3 + text.Width + pad, right: false);
            ctx.DrawRectangle(UiColors.Accent, BadgeEdge, box, 3, 3);
            using (ctx.PushTransform(Matrix.CreateScale(icon / 24, icon / 24)
                                     * Matrix.CreateTranslation(box.X + pad, box.Center.Y - icon / 2)))
                ctx.DrawGeometry(null, DoorPen, DoorOpen);
            Overlay.DrawText(ctx, text, size, box.X + pad + icon + 3, box.Center.Y);
            badges.Add((box, screen));
        }

        // The edit button, on the hovered screen only — and not mid-drag, when the pointer is
        // carrying something rather than pointing at a screen.
        if (HoverCell is not { } hc || bandStart is not null || moveStart is not null
            || resizeDrag is not null || pixelStart is not null || stroke.Active) return;
        int hovered = ScreenOf(hc);
        var sr = ScreenRect(hovered, z);
        if (sr.Width <= 0) return;
        var label = Overlay.Text("Edit exit", size);
        var bb = InView(sr, label.Width + pad * 2, right: true);
        ctx.DrawRectangle(UiColors.SelectionFill, LabelEdge, bb, 3, 3);
        Overlay.DrawText(ctx, label, size, bb.X + pad, bb.Center.Y);
        ExitEditButton = (bb, hovered);
    }

    /// <summary>Lucide's door-open, the same glyph as the Exits toggle, in its 24px box.</summary>
    private static readonly Geometry DoorOpen = Geometry.Parse(
        "M13 4h3a2 2 0 0 1 2 2v14 M2 20h3 M13 20h9 M10 12v.01 M13 4.562v16.157a1 1 0 0 1-1.242.97L5 20V5.562a2 2 0 0 1 1.515-1.94l4-1A2 2 0 0 1 13 4.562Z");
    private static readonly Pen DoorPen = new(Brushes.White, 2.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    /// <summary>
    /// The entrances overlay: a marker per place this level puts Mario, standing ON the spot with its
    /// kind written beside it. The one being dragged is drawn at the cursor rather than at its
    /// stored position, snapped to the 16px cell as it moves — cells are what the ROM stores.
    /// </summary>
    private void DrawEntrances(DrawingContext ctx, double z)
    {
        if (Source is not { HasImages: true }) return;

        editBadges.Clear();
        labelBoxes.Clear();
        var placed = new List<Rect>();
        foreach (var e in Entrances)
        {
            // The dragged one is drawn from the drag's own copy, so it follows the cursor.
            var shown = dragEntrance is { } d && d.E.Kind == e.Kind && d.E.Index == e.Index ? d.E : e;
            var r = MarkerRect(shown, z);

            // Mario himself, standing where the game will put him, drawn cell-sharp at the zoom.
            // Without the ROM's graphics (blob failed to decode) a red cap with a white M stands in.
            if (MarioIcon is { } icon)
                iconBlit.Draw(this, ctx, icon, new Rect(0, 0, 16, 32), r, VisualRoot?.RenderScaling ?? 1);
            else
            {
                var cap = new Rect(r.Center.X - 9, r.Y, 18, 18);
                ctx.DrawEllipse(MarioRed, CapEdge, cap.Center, 9, 9);
                Overlay.Label(ctx, "M", 11, cap.Center);
            }
            ctx.DrawRectangle(null, BadgeEdge, r);

            var label = Overlay.Text(shown.Label, 11);
            var box = new Rect(r.Right + 3, r.Y + 1, label.Width + 11, 16);
            // Entrances often share a spot (the main entrance and the midway, say), and their
            // labels would land on top of each other: each one steps down below any it would hide.
            while (placed.Exists(b => b.Intersects(box))) box = box.Translate(new Vector(0, 18));
            placed.Add(box);
            ctx.DrawRectangle(UiColors.SelectionFill, LabelEdge, box, 3, 3);
            Overlay.DrawText(ctx, label, 11, box.X + 5, box.Center.Y);
            // Generous sideways — crossing the 3px gap to the badge must not drop it — but only a
            // pixel up and down, or a stacked label's hover would reach into its neighbour's.
            labelBoxes.Add((box.Inflate(new Thickness(6, 1)), e));

            // Hovered: an edit badge after the label, the way into the entrance's settings.
            if (hoverEntrance is { } h && h.Kind == e.Kind && h.Index == e.Index && dragEntrance is null)
            {
                var pencil = Overlay.Text("edit", 11);
                var bb = new Rect(box.Right + 3, box.Y, pencil.Width + 11, 16);
                ctx.DrawRectangle(UiColors.SelectionFill, LabelEdge, bb, 3, 3);
                Overlay.DrawText(ctx, pencil, 11, bb.Center.X - pencil.Width / 2, bb.Center.Y);
                editBadges.Add((bb.Inflate(new Thickness(4)), e));
            }
        }
    }

    private static readonly Pen BadgeEdge = new(Brushes.White, 1);
    private static readonly Pen CapEdge = new(Brushes.White, 1.5);
    private static readonly Pen LabelEdge = new(UiColors.Selection, 1);

    /// <summary>Mario's cap red. Not from the ROM's palette on purpose: the marker has to read
    /// against whatever artwork is under it, and the level's own colours are the artwork.</summary>
    private static readonly IBrush MarioRed = new SolidColorBrush(Color.Parse("#D63A2F"));
}
