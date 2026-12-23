using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PipeDream.Ui;

/// <summary>
/// The canvases' selection (<see cref="Overlay.Selection"/>) as a control, for artwork that is not
/// drawn by a canvas: a picture in a list row or a card, a tile on a dialog's sheet. In a list the
/// style in App.axaml shows it on the selected rows; elsewhere whoever adds it says when.
/// A whole picture gets the border alone (its row or card is lit already, and a graphics card's
/// colours are being judged); a tile picked on a sheet (<see cref="At"/>) gets the fill too.
/// </summary>
public sealed class SelectionBox : Control
{
    public SelectionBox()
    {
        IsHitTestVisible = false;
        Overlay.Follow(this);
    }

    private bool filled;

    public override void Render(DrawingContext ctx)
    {
        var r = new Rect(Bounds.Size);
        if (filled) Overlay.Selection(ctx, r); else Overlay.Marquee(ctx, r);
    }

    /// <summary>A picture with the border over it. Leave <paramref name="picked"/> out in a list row.</summary>
    public static Panel Over(Control picture, bool? picked = null)
    {
        var box = new SelectionBox();
        if (picked is { } on) box.IsVisible = on;
        // The panel stands where the picture stood, and is the picture's size, so the border is too.
        var panel = new Panel { Margin = picture.Margin, HorizontalAlignment = picture.HorizontalAlignment,
                                VerticalAlignment = picture.VerticalAlignment, Children = { picture, box } };
        picture.Margin = default;
        return panel;
    }

    /// <summary>The border on a <paramref name="size"/>-pixel square at (x, y) of a dialog's sheet,
    /// drawn at scale.</summary>
    public static SelectionBox At(int x, int y, int size, int scale)
    {
        var box = new SelectionBox { filled = true, Width = size * scale, Height = size * scale };
        Canvas.SetLeft(box, x * scale); Canvas.SetTop(box, y * scale);
        return box;
    }
}
