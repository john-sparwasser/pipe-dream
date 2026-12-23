using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PipeDream.Ui;

/// <summary>
/// The chrome every canvas draws over its artwork — a settled selection, a live rubber band,
/// the tile under the pointer — drawn one way, from pens made once.
/// "These tiles are selected" has to read the same on the level, the Map16 sheet and the
/// background; when each canvas built its own Pen per frame they did not quite.
/// </summary>
internal static class Overlay
{
    private static readonly Pen SelectionPen = new(UiColors.Selection, 1);
    private static readonly Pen BandPen = new(UiColors.Band, 1);
    private static readonly Pen GrabPen = new(UiColors.Grab, 1);
    private static readonly Pen BrushPen = new(UiColors.Brush, 1);
    private static readonly Pen AntsUnder = new(Brushes.Black, 1);
    private static readonly Pen RingUnder = new(Brushes.Black, 3);
    private static readonly Pen RingOver = new(Brushes.White, 1.5);
    private static readonly Pen RingSelected = new(UiColors.Selection, 1.5);
    private static readonly Pen AreaPen = new(UiColors.AreaLabel, 1.5) { DashStyle = DashStyle.Dash };
    private static readonly Pen CameraPen = new(UiColors.CameraEdge, 1.5) { DashStyle = DashStyle.Dash };
    private static readonly Pen CameraBandPen = new(UiColors.CameraBand, 1) { DashStyle = DashStyle.Dash };
    private static readonly Pen CameraBandFlatPen = new(UiColors.CameraBandFlat, 1) { DashStyle = DashStyle.Dash };
    private static readonly Pen CameraBandFaintPen = new(UiColors.CameraBandFaint, 1) { DashStyle = DashStyle.Dash };
    private static readonly Pen CameraSpawnPen = new(UiColors.Sprite, 1) { DashStyle = DashStyle.Dash };
    private static readonly Pen BadgeEdge = new(Brushes.Black, 1);
    private static readonly Pen SpritePen = new(UiColors.Sprite, 2);
    private static readonly Pen Rung = new(Brushes.Black, 1.5);
    private static readonly Pen Cross = new(Brushes.Black, 2);
    private static readonly IBrush BadgeFill = new SolidColorBrush(Color.FromArgb(0xC8, 0x14, 0x14, 0x18));

    /// <summary>A hairline box just inside <paramref name="r"/>. A pen straddles the edge it is
    /// given, so a 1px line on a whole pixel smears over two; half a pixel in, it covers exactly one.</summary>
    // ponytail: 1 DIP, so two pixels on a 200% display; divide by RenderScaling if that reads thick.
    private static void Hairline(DrawingContext ctx, IBrush? fill, Pen pen, Rect r)
    {
        double x = Math.Round(r.X), y = Math.Round(r.Y);
        ctx.DrawRectangle(fill, pen, new Rect(x + 0.5, y + 0.5, Math.Max(0, Math.Round(r.Right) - x - 1),
                                              Math.Max(0, Math.Round(r.Bottom) - y - 1)));
    }

    /// <summary>Which of the four steps of its march a selection's border is on. It is the tile
    /// animation's phase, set as that steps, so the march needs no clock of its own.</summary>
    // ponytail: View ▸ Animate tiles off stands the border still; give it a timer if that matters.
    public static int March
    {
        get => march;
        set { if (march != value) { march = value; Marched?.Invoke(); } }
    }
    private static int march;
    private static event Action? Marched;

    /// <summary>Repaint a control each time the march steps, for one that draws a selection and does
    /// not repaint with the tile animation anyway — or only <paramref name="when"/> it has one to
    /// draw. Only while it is in a window: this event is static, and would keep a closed window's
    /// controls alive.</summary>
    public static void Follow(Control c, Func<bool>? when = null)
    {
        Action step = () => { if (c.IsEffectivelyVisible && when?.Invoke() != false) c.InvalidateVisual(); };
        c.AttachedToVisualTree += (_, _) => Marched += step;
        c.DetachedFromVisualTree += (_, _) => Marched -= step;
    }

    /// <summary>How many controls <see cref="Follow"/> is repainting: what a test can pin.</summary>
    internal static int Followers => Marched?.GetInvocationList().Length ?? 0;

    private static readonly Pen[] SelectionAnts = Ants(UiColors.Selection), SpriteAnts = Ants(UiColors.Sprite),
                                  ArmedAnts = Ants(UiColors.Accent);

    /// <summary>One pen per step: 4px dashes 4px apart, 2px further round each time, so the fourth
    /// step runs into the first. The extra half pixel puts the dash ends on whole pixels — the
    /// border starts half a pixel in (<see cref="Hairline"/>).</summary>
    private static Pen[] Ants(IBrush ink)
        => [.. Enumerable.Range(0, 4).Select(step => new Pen(ink, 1) { DashStyle = new DashStyle([4, 4], 8.5 - step * 2) })];

    /// <summary>A settled selection's border: dashes in its hue marching over black, so it moves
    /// against any art and shows on any colour.</summary>
    private static void Marching(DrawingContext ctx, IBrush? fill, Pen[] ants, Rect r)
    {
        Hairline(ctx, fill, AntsUnder, r);
        Hairline(ctx, null, ants[March & 3], r);
    }

    /// <summary>A settled selection: translucent fill under a marching border. While it is still being
    /// dragged out it is a <see cref="Band"/>.</summary>
    public static void Selection(DrawingContext ctx, Rect r) => Marching(ctx, UiColors.SelectionFill, SelectionAnts, r);

    /// <summary>What a click would take: a solid hairline. Solid is for what follows the pointer —
    /// this and the live bands; only what is picked marches.</summary>
    public static void Outline(DrawingContext ctx, Rect r) => Hairline(ctx, null, SelectionPen, r);

    /// <summary>A live rubber band, before it settles into a selection.</summary>
    public static void Band(DrawingContext ctx, Rect r) => Hairline(ctx, null, BandPen, r);

    /// <summary>The cell the pointer is over: lit up, not ringed. Its own mark rather than a
    /// second use of <see cref="Band"/>, which is the rubber band three other canvases draw.</summary>
    public static void Hover(DrawingContext ctx, Rect r) => ctx.DrawRectangle(UiColors.HoverFill, null, r);

    /// <summary>The edge of a named area of the overworld canvas — a dashed frame, so it reads as
    /// an annotation over the map rather than a selection on it.</summary>
    public static void Area(DrawingContext ctx, Rect r) => ctx.DrawRectangle(null, AreaPen, r);

    /// <summary>The camera view's visible screen — the same dashed frame the overworld's areas
    /// wear, for the same reason: it annotates the level rather than selecting anything in it.</summary>
    public static void CameraScreen(DrawingContext ctx, Rect r) => ctx.DrawRectangle(null, CameraPen, r);

    /// <summary>A selected sprite on the level canvas.</summary>
    public static void SpriteSelection(DrawingContext ctx, Rect r) => Marching(ctx, UiColors.SpriteFill, SpriteAnts, r);

    /// <summary>An overworld sprite with no picture: a box in the sprites' hue, selected or not.</summary>
    public static void Sprite(DrawingContext ctx, Rect r) => ctx.DrawRectangle(UiColors.SpriteFill, SpritePen, r);

    /// <summary>A sprite spawn column beside the camera screen — the one 16px strip the loader
    /// tests as the screen moves that way. The sprites' own teal, so it reads with the sprite
    /// overlay rather than as another piece of the camera.</summary>
    public static void CameraSpawn(DrawingContext ctx, Rect r) => ctx.DrawRectangle(UiColors.SpriteFill, CameraSpawnPen, r);

    /// <summary>One band inside the camera screen: where the player is held while the screen
    /// scrolls. Filled as well as framed — three dashed rectangles inside a fourth read as a
    /// diagram, where a tinted strip reads as a region.</summary>
    public static void CameraBand(DrawingContext ctx, Rect r, bool vertical, bool faint = false)
        => ctx.DrawRectangle(faint ? UiColors.CameraBandFillFaint
                                   : vertical ? UiColors.CameraBandFill : UiColors.CameraBandFillFlat,
                             faint ? CameraBandFaintPen
                                   : vertical ? CameraBandPen : CameraBandFlatPen, r);

    /// <summary>While a link is armed: a tile it can land on, and the tile it comes from. Lit
    /// rather than ringed, as <see cref="Hover"/> is — a ring on every candidate at once reads
    /// as a grid, not as a set of choices.</summary>
    public static void LinkTarget(DrawingContext ctx, Rect r) => ctx.DrawRectangle(UiColors.LinkTarget, null, r);

    public static void LinkSource(DrawingContext ctx, Rect r) => Marching(ctx, UiColors.LinkSource, SelectionAnts, r);

    /// <summary>A band that takes tiles as a brush rather than selecting — its own hue, because
    /// the two gestures look identical otherwise and do very different things.</summary>
    public static void Grab(DrawingContext ctx, Rect r) => Hairline(ctx, null, GrabPen, r);

    /// <summary>From a transition to where it leads: a dashed line in the armed colour, black under
    /// it so it reads over any land.</summary>
    public static void LinkLine(DrawingContext ctx, Point a, Point b)
    {
        ctx.DrawLine(LinkLineUnder, a, b);
        ctx.DrawLine(LinkLinePen, a, b);
    }

    private static readonly Pen LinkLineUnder = new(Brushes.Black, 4);
    private static readonly Pen LinkLinePen = new(UiColors.Accent, 2) { DashStyle = DashStyle.Dash };

    /// <summary>Where a stamp would land.</summary>
    public static void Brush(DrawingContext ctx, Rect r) => Hairline(ctx, null, BrushPen, r);

    /// <summary>One thing singled out beside a selection — the picked step among its event's
    /// pieces, the tile a picked transition leads to. The selection's border in the accent, over a
    /// deeper fill, so the two are told apart.</summary>
    public static void Armed(DrawingContext ctx, Rect r) => Marching(ctx, UiColors.ArmedHalo, ArmedAnts, r);

    /// <summary>A selection's border alone, where a fill would tint colours being judged: pixels
    /// being painted, a sheet's preview.</summary>
    public static void Marquee(DrawingContext ctx, Rect r) => Marching(ctx, null, SelectionAnts, r);

    /// <summary>Black under white: a ring in one colour disappears against a swatch of that
    /// colour, which for a colour control is every colour.</summary>
    public static void Ring(DrawingContext ctx, Rect r)
    {
        ctx.DrawRectangle(null, RingUnder, r);
        ctx.DrawRectangle(null, RingOver, r);
    }

    /// <summary>The same ring in the selection colour — a run of swatches a preview points at,
    /// which is a selection rather than the one armed pick.</summary>
    public static void SelectionRing(DrawingContext ctx, Rect r)
    {
        ctx.DrawRectangle(null, RingUnder, r);
        ctx.DrawRectangle(null, RingSelected, r);
    }

    /// <summary>Badge text in the UI face, white unless told otherwise. Made separately from the
    /// draw because a badge is sized to its text first.</summary>
    public static FormattedText Text(string s, double size, IBrush? ink = null)
        => new(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
               Typeface.Default, size, ink ?? Brushes.White);

    /// <summary>Draw text so its CAP HEIGHT straddles <paramref name="midY"/>. FormattedText's
    /// Height carries the font's descent and line gap, and digits and capitals have no
    /// descenders, so centring on the line box parks the text against the top of a badge.
    /// DrawText takes the top of the line box, hence the Baseline term.</summary>
    public static void DrawText(DrawingContext ctx, FormattedText t, double size, double x, double midY)
        => ctx.DrawText(t, new Point(x, midY + size * 0.72 / 2 - t.Baseline));

    /// <summary>One label, centred on a point.</summary>
    public static void Label(DrawingContext ctx, string s, double size, Point centre, IBrush? ink = null)
    {
        var t = Text(s, size, ink);
        DrawText(ctx, t, size, centre.X - t.Width / 2, centre.Y);
    }

    /// <summary>A small text badge — digits on a dark box — with its top-left at <paramref name="at"/>.
    /// Returns the box so a caller can stack the next one under it.</summary>
    public static Rect Badge(DrawingContext ctx, string s, double size, Point at, IBrush? fill = null, IBrush? ink = null)
    {
        var t = Text(s, size, ink);
        var box = new Rect(at.X, at.Y, t.Width + size * 0.5, size * 1.3);
        ctx.DrawRectangle(fill ?? BadgeFill, BadgeEdge, box, 2, 2);
        DrawText(ctx, t, size, box.X + size * 0.25, box.Center.Y);
        return box;
    }

    /// <summary>The land an event step lays down: a filled, outlined footprint in the event hue.</summary>
    public static void EventPiece(DrawingContext ctx, Rect r) => ctx.DrawRectangle(UiColors.EventFill, EventEdge, r);
    private static readonly Pen EventEdge = new(UiColors.EventBadge, 1.5);

    /// <summary>Lunar Magic's colours over an invisible layer 1 path cell: a translucent fill in
    /// the kind's hue, rungs across a climb, an X where Mario can stand but not enter.</summary>
    public static void Path(DrawingContext ctx, Rect r, Overworld.PathKind kind)
    {
        switch (kind)
        {
            case Overworld.PathKind.Walk: ctx.FillRectangle(UiColors.PathWalk, r); break;
            case Overworld.PathKind.Swim: ctx.FillRectangle(UiColors.PathSwim, r); break;
            case Overworld.PathKind.Exit: ctx.FillRectangle(UiColors.PathExit, r); break;
            case Overworld.PathKind.Climb:
                ctx.FillRectangle(UiColors.PathClimb, r);
                for (int i = 1; i <= 3; i++)
                {
                    double y = r.Top + r.Height * i / 4;
                    ctx.DrawLine(Rung, new Point(r.Left + 2, y), new Point(r.Right - 2, y));
                }
                break;
            case Overworld.PathKind.Stop:
                ctx.DrawLine(Cross, new Point(r.Left + 3, r.Top + 3), new Point(r.Right - 3, r.Bottom - 3));
                ctx.DrawLine(Cross, new Point(r.Right - 3, r.Top + 3), new Point(r.Left + 3, r.Bottom - 3));
                break;
        }
    }
}
