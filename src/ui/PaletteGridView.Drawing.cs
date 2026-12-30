using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PipeDream.Ui;

// PaletteGridView — swatches and overlays. Geometry and gestures live in PaletteGridView.cs.
public partial class PaletteGridView
{
    private static readonly Pen GridPen = new(new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)));
    private static readonly IBrush Veil = new SolidColorBrush(Color.FromArgb(0xA8, 0x10, 0x12, 0x16));

    private static readonly Pen HoverWhite = new(Brushes.White, 1), HoverBlack = new(Brushes.Black, 1);

    private static readonly IBrush Tray = new SolidColorBrush(Color.Parse("#19191D"));
    private static readonly Pen TrayEdge = new(new SolidColorBrush(Color.Parse("#2D2D33")));
    private static readonly IBrush Coordinate = new SolidColorBrush(Color.Parse("#A4A4B0"));
    private static readonly IBrush Current = new SolidColorBrush(Color.Parse("#235487"));
    private static readonly Pen SwatchEdge = new(new SolidColorBrush(Color.Parse("#24FFFFFF")));
    private static readonly Pen BlueRing = new(new SolidColorBrush(Color.Parse("#59AFFF")), 2);

    public override void Render(DrawingContext ctx)
    {
        if (Cell <= Gap + 2) return;
        if (Headers) DrawTray(ctx);
        for (int i = 0; i < Count; i++)
            if (!HideFirst || i != 0) DrawSwatch(ctx, i);
        DrawPreview(ctx);
        DrawSelection(ctx);
    }

    private void DrawTray(DrawingContext ctx)
    {
        var tray = new Rect(0, 0, Extent(Cols), Extent(Rows));
        ctx.DrawRectangle(Tray, TrayEdge, tray.Deflate(0.5), 8, 8);
        int focus = hoverIndex >= 0 ? hoverIndex : Selected;
        double size = Math.Min(12, Cell * 0.62);
        double mid = Frame + Axis / 2;
        var face = this.TryFindResource("MonoFont", out var font) && font is FontFamily family
            ? new Typeface(family) : Typeface.Default;
        for (int x = 0; x < Cols; x++)
            Label(x, new Point(CellBounds(x).Center.X, mid), true);
        for (int y = 0; y < Rows; y++)
            Label(y, new Point(mid, CellBounds(y * Cols).Center.Y), false);

        void Label(int value, Point center, bool column)
        {
            bool Matches(int i) => i >= 0 && i < Count && !(HideFirst && i == 0)
                && (column ? i % Cols : i / Cols) == value;
            bool active = Matches(focus);
            if (active)
            {
                double r = Math.Min(10, Cell / 2);
                ctx.DrawRectangle(Current, null, new Rect(center.X - r, center.Y - r, 2 * r, 2 * r), 4, 4);
            }
            var ink = active || Matches(Selected) ? Brushes.White : Coordinate;
            var text = new FormattedText($"{value}", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, face, size, ink);
            Overlay.DrawText(ctx, text, size, center.X - text.Width / 2, center.Y);
        }
    }

    // Snap shared boundaries once so fractional drawer widths leave even two-pixel gaps.
    private Rect PaintBounds(int index)
    {
        var cell = CellBounds(index);
        if (Gap == 0) return cell;
        return new Rect(new Point(Math.Round(cell.X), Math.Round(cell.Y)),
                        new Point(Math.Round(cell.Right), Math.Round(cell.Bottom))).Deflate(Gap / 2);
    }

    private void DrawSwatch(DrawingContext ctx, int i)
    {
        var r = PaintBounds(i);
        uint v = i < Colors.Length ? Colors[i] : 0xFF000000u;
        var swatch = UiColors.FromRgba(v);
        double radius = Gap > 0 ? 2 : 0;
        ctx.DrawRectangle(new SolidColorBrush(swatch), null, r, radius, radius);
        bool off = IsDisabled?.Invoke(i) == true || !InPreview(i);
        if (off) ctx.DrawRectangle(Veil, null, r, radius, radius);
        if (Gap == 0) ctx.DrawRectangle(null, GridPen, r);
        else ctx.DrawRectangle(null, SwatchEdge, r.Deflate(0.5), 2, 2);
        if (IsEdited?.Invoke(i) == true)
            ctx.FillRectangle(UiColors.Selection, new Rect(r.Right - 5, r.Top + 2, 3, 3));
        if (ShowHoverIndex && i == hoverIndex)
            Overlay.Label(ctx, $"{i}", Cell * 0.55, r.Center,
                          off || Luminance(swatch) < 0.55 ? Brushes.White : Brushes.Black);
    }

    private void DrawPreview(DrawingContext ctx)
    {
        // The rings go over every swatch, so a run that wraps a row still reads as one run.
        foreach (var (start, count, label) in preview ?? [])
        {
            for (int i = start; i < start + count; i += Cols - i % Cols)
            {
                int run = Math.Min(count - (i - start), Cols - i % Cols);
                var box = CellBounds(i).Union(CellBounds(i + run - 1));
                Overlay.SelectionRing(ctx, box);
            }
            if (label.Length == 0) continue;
            // Which run this is, in its first swatch. Ink chosen against that swatch, except on
            // the hidden index 0 — nothing is painted there, so the panel behind it decides.
            var first = CellBounds(start);
            bool blank = (HideFirst && start == 0) || start >= Colors.Length;
            var over = blank ? Color.FromRgb(0x10, 0x12, 0x16)     // the panel shows through
                             : UiColors.FromRgba(Colors[start]);
            Overlay.Label(ctx, label, Cell * 0.5, first.Center, Luminance(over) < 0.55 ? Brushes.White : Brushes.Black);
        }
    }

    private void DrawSelection(DrawingContext ctx)
    {
        if (Selected >= 0 && Selected < Count && !(HideFirst && Selected == 0))
        {
            if (Gap == 0) Overlay.Ring(ctx, CellBounds(Selected));
            else
            {
                var r = PaintBounds(Selected);
                ctx.DrawRectangle(null, HoverBlack, r.Deflate(0.5), 2, 2);
                ctx.DrawRectangle(null, BlueRing, r.Inflate(1), 3, 3);
            }
        }
        if (!Selectable || hoverIndex < 0 || hoverIndex >= Count || (HideFirst && hoverIndex == 0)) return;
        if (Gap > 0)
        {
            if (hoverIndex == Selected) return;
            var chip = PaintBounds(hoverIndex);
            ctx.DrawRectangle(null, HoverBlack, chip.Deflate(0.5), 2, 2);
            ctx.DrawRectangle(null, HoverWhite, chip.Inflate(0.5), 3, 3);
            return;
        }
        bool light = hoverIndex < Colors.Length && Luminance(UiColors.FromRgba(Colors[hoverIndex])) >= 0.85;
        ctx.DrawRectangle(null, light ? HoverBlack : HoverWhite, CellBounds(hoverIndex).Deflate(0.5));
    }

    /// <summary>Perceived brightness, 0-1. Rec.601 weights: cheap, and the question is only
    /// "does black or white read on this", which it answers as well as anything costlier.</summary>
    internal static double Luminance(Color c)
        => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
}
