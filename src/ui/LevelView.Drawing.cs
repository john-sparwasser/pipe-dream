using Avalonia;
using Avalonia.Media;

namespace PipeDream.Ui;

/// <summary>
/// What the level canvas draws, back to front: the level, the grid, the hitboxes, the selection and
/// the bands. The overlays it calls last are in LevelView.Overlays.cs; input is in LevelView.cs.
/// </summary>
public partial class LevelView
{
    /// <summary>Pixel-art drawing, the same rule every other pixel surface uses. Also the source of
    /// the diagnostics below, which are what a test can pin when it cannot time a frame.</summary>
    private readonly PixelBlit blit = new();
    private readonly PixelBlit iconBlit = new();   // its own intermediate: the level's is sized to the level

    internal PixelSize ScalerSize => blit.MidSize;
    internal int ScalerBuilds => blit.Builds;
    internal int ScalerTarget => blit.FinIndex;
    internal string LastDraw => blit.LastDraw;

    public override void Render(DrawingContext ctx)
    {
        var bounds = new Rect(Bounds.Size);
        // Unused space — right of and below the level, or all of it before a ROM opens — is
        // the diamond desk the ImGui editor drew; the level image covers its own area next.
        ctx.FillRectangle(UiColors.DeskPattern, bounds);
        if (Source?.For(Phase) is not { } bmp) return;

        // One scaled blit of whatever the control covers; the ScrollViewer clips it to the
        // viewport. The Origin/Min dance only does anything when Origin is set by hand.
        double z = Zoom;
        var src = new Rect(Origin.X / z, Origin.Y / z, Math.Min(bounds.Width / z, bmp.PixelSize.Width),
                           Math.Min(bounds.Height / z, bmp.PixelSize.Height));
        var dst = new Rect(0, 0, src.Width * z, src.Height * z);
        blit.Draw(this, ctx, bmp, src, dst, VisualRoot?.RenderScaling ?? 1);

        if (ShowGrid) DrawScreenBoundaries(ctx, dst, z);
        if (ShowCamera) DrawCamera(ctx, z);
        if (Hitboxes is not null || Spawns is not null) DrawCellOverlays(ctx, z);

        if (Mode == EditMode.Sprites && Sprites is { } spv)
        {
            // Sprites highlight over their whole PIXEL display, not their spawn cell — the
            // cell is often nowhere near what you can see.
            foreach (int i in spv.Selection)
            {
                if (i >= spv.Sprites.Sprites.Count) continue;
                var (x0, y0, x1, y1) = spv.PixelRect(i);
                Overlay.SpriteSelection(ctx, PixelRect(x0, y0, x1 - x0, y1 - y0, z));
            }
            if (PixelBand is { } pb) Overlay.Band(ctx, PixelRect(pb.X, pb.Y, pb.W, pb.H, z));
        }
        // Selection: the object's real footprint, from the tracked render, in the same filled
        // ring the Map16 and background canvases use — "these tiles are selected" reads the
        // same in every editor.
        else if (Edit is { } ed)
            foreach (int i in ed.Selection)
                if (ed.BBox(i) is { } b) Overlay.Selection(ctx, CellRect(b.X, b.Y, b.W, b.H, z));

        // Handles on an idle selection. A resize drag applies live, so the selection box above
        // IS the preview; the handles sit out until the drag lets go.
        if (Edit is { Selection.Count: > 0 } he && bandStart is null && moveStart is null && resizeDrag is null)
            DrawHandles(ctx, he, z);

        // Rubber band: cyan while selecting, green while grabbing tiles — the ImGui colours.
        // The lasso follows the cursor exactly; only a GRAB snaps, because it takes whole cells.
        if (grabbing)
        {
            if (Band is { } band && bandStart is not null)
                Overlay.Grab(ctx, CellRect(band.X, band.Y, band.W, band.H, z));
        }
        else if (PixelBand is { } lasso && bandStart is not null)
            Overlay.Band(ctx, PixelRect(lasso.X, lasso.Y, lasso.W, lasso.H, z));

        // The overlays last, over the selection: they are read alongside the edit, not instead of it.
        if (ShowExits) DrawExits(ctx, z);
        if (ShowEntrances) DrawEntrances(ctx, z);
    }

    private Rect CellRect(int x, int y, int w, int h, double z)
        => new(x * 16 * z - Origin.X, y * 16 * z - Origin.Y, w * 16 * z, h * 16 * z);

    private Rect PixelRect(int x, int y, int w, int h, double z)
        => new(x * z - Origin.X, y * z - Origin.Y, w * z, h * z);

    /// <summary>Knobs on the enabled edges' midpoints and on all corners (a corner resizes
    /// whichever axes are enabled), vector-editor style — same layout as the ImGui tool.</summary>
    private void DrawHandles(DrawingContext ctx, LevelEdit ed, double z)
    {
        if (ed.SelectionBounds() is not { } b) return;
        var (wOk, hOk) = ed.CanResizeSelection();
        if (wOk || hOk) Grips.Draw(ctx, CellRect(b.X, b.Y, b.W, b.H, z), wOk, hOk);
    }

    /// <summary>Hitboxes and spawns over the cells in view — only those, a level is thousands
    /// wide. Spawns draw a row above their block, so the walk starts one row early.</summary>
    private void DrawCellOverlays(DrawingContext ctx, double z)
    {
        var vis = PixelBlit.Visible(this);
        int cols = (Source?.PxW ?? 0) / 16, rows = (Source?.PxH ?? 0) / 16;
        double cell = 16 * z;
        int x0 = Math.Max(0, (int)((vis.X + Origin.X) / cell) - 1), x1 = Math.Min(cols - 1, (int)((vis.Right + Origin.X) / cell) + 1);
        int y0 = Math.Max(0, (int)((vis.Y + Origin.Y) / cell)), y1 = Math.Min(rows - 1, (int)((vis.Bottom + Origin.Y) / cell) + 1);
        for (int cy = y0; cy <= y1; cy++)
            for (int cx = x0; cx <= x1; cx++)
            {
                if (Hitboxes is { } hit) HitboxOverlay.Draw(ctx, hit(cx, cy), CellRect(cx, cy, 1, 1, z));
                if (Spawns is { } sp && TileAt is { } at) sp.Draw(this, ctx, at(cx, cy), CellRect(cx, cy, 1, 1, z));
            }

        if (Spawns is not { } overlay || !ShowSprites || Sprites is not { } sprites) return;
        foreach (var (x, y, number) in sprites.BlockSpawns())
        {
            if (!vis.Intersects(PixelRect(x - 8, y - 16, 32, 32, z))) continue;
            overlay.DrawSprite(this, ctx, number, PixelRect(x, y, 16, 16, z));
        }
    }

    /// <summary>SMW screens are 16 cells wide; the boundary lines are the editor's main orientation cue.</summary>
    private void DrawScreenBoundaries(DrawingContext ctx, Rect dst, double z)
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)));
        double step = 16 * 16 * z;
        for (double x = -Origin.X % step; x < dst.Width; x += step)
            ctx.DrawLine(pen, new Point(x, 0), new Point(x, dst.Height));
    }
}
