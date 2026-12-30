using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace PipeDream.Ui;

/// <summary>
/// A clickable grid of colour swatches. Two uses, which is why the shape is a property rather
/// than a constant: the whole of CGRAM as 16x16 in the Palette tab (rows 0-7 background and
/// foreground, 8-F sprites), and a single palette row as 16x1 as the GFX editor's paint colours.
///
/// Edited entries are marked, because an edit is invisible otherwise — a colour nudged by one
/// step looks like the original, and "which of these did I change" is the question you ask
/// immediately afterwards.
/// </summary>
public partial class PaletteGridView : Control
{
    // Setting these RESHAPES the control, so they invalidate measure: a grid that switches
    // between sixteen wide and four keeps its old width otherwise, and the swatches spread out
    // to fill it rather than the strip getting narrower.
    public int Cols { get => cols; set { cols = value; InvalidateMeasure(); } }
    public int Rows { get => rows; set { rows = value; InvalidateMeasure(); } }
    private int cols = 16, rows = 16;
    public int Count => Cols * Rows;

    public double Cell { get; set; } = 28;

    /// <summary>Size the swatches to the width on offer instead of to <see cref="Cell"/> — the
    /// Palette drawer's grid, whose zoom is the drawer's width like every other drawer sheet.
    /// Swatches are vector squares, so any size is a clean size.</summary>
    public bool FitWidth { get; set; }

    /// <summary>How many columns <see cref="FitWidth"/> sizes the swatches for; 0 = <see cref="Cols"/>.
    /// The Palette drawer pins this at 16 so narrowing to layer 3's four columns keeps the
    /// swatches the size they were, rather than blowing four of them up to the drawer's width.</summary>
    public int FitCols { get; set; }

    /// <summary>The Palette drawer numbers both axes and separates the palette into quadrants.</summary>
    public bool Headers { get; set; }

    /// <summary>Inset the drawer's swatches without shrinking the click targets.</summary>
    public double Gap { get; set; }

    private const double Frame = 6, Axis = 24, Gutter = 7;
    public double HeaderSize => Headers ? Frame + Axis : 0;

    /// <summary>The colours to draw, RGBA, row-major.</summary>
    public uint[] Colors { get; set; } = new uint[256];

    /// <summary>Which indices carry an edit, for the marker. Null = mark nothing.</summary>
    public Func<int, bool>? IsEdited { get; set; }

    /// <summary>Hover text for one swatch, as the ImGui grid showed it. Null = no tooltip.</summary>
    public Func<int, string>? Describe { get; set; }

    /// <summary>Swatches that cannot be chosen — a colour index this ROM's bit depth cannot
    /// store. Drawn under a veil and inert to clicks, rather than hidden: the colour is really
    /// there in CGRAM, and a row that stops at 8 reads as if the palette were 8 colours long.
    /// Null = everything is selectable.</summary>
    public Func<int, bool>? IsDisabled { get; set; }

    /// <summary>Print the index inside the swatch the pointer is over. For the paint row, where
    /// "which colour number is this" is the question asked constantly.</summary>
    public bool ShowHoverIndex { get; set; }

    /// <summary>Leave cell 0 empty — the Palette tab breaks the background colour out into its
    /// own swatch above the grid, so the grid must not offer it twice. Hidden, not shifted:
    /// every other index keeps its place.</summary>
    public bool HideFirst { get; set; }

    public int Selected { get; private set; } = -1;

    /// <summary>False for a grid that only SHOWS a palette — the Map16 gutter, where a tile picks
    /// a row rather than a colour. Clicks do nothing and nothing is ever ringed.</summary>
    public bool Selectable { get; set; } = true;

    public event EventHandler<int>? SelectionChanged;

    /// <summary>The swatch under the pointer changed; -1 when it left the swatches. For a grid
    /// that reads the hovered colour out somewhere of its own instead of in a tooltip.</summary>
    public event EventHandler<int>? HoverChanged;

    /// <summary>
    /// The palette editor's shortcuts. Ctrl, Alt or Cmd + click selects a swatch and nothing more
    /// — it raises <see cref="QuietSelect"/> instead of <see cref="SelectionChanged"/>, so no
    /// picker opens. Right-click raises <see cref="CopyHere"/> on the swatch clicked: lay the
    /// selected colour there. Alt or Cmd + right-click raises <see cref="GradientHere"/>: blend
    /// from the selected colour to the clicked one across every swatch between. Control works as
    /// Control on the Mac too, by request. Off by default: on a paint row a quiet selection would
    /// ring a colour the brush never took.
    /// </summary>
    public bool CopyGestures { get; set; }
    public event EventHandler<int>? QuietSelect;
    public event EventHandler<int>? CopyHere;
    public event EventHandler<int>? GradientHere;

    private const KeyModifiers QuietSelectKeys = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta;
    private const KeyModifiers GradientKeys = KeyModifiers.Alt | KeyModifiers.Meta;

    public PaletteGridView() => Focusable = true;

    public void Select(int index)
    {
        Selected = index >= 0 && index < Count ? index : -1;
        InvalidateVisual();
    }

    public int? IndexAt(Point p)
    {
        if (AxisIndex(p.X, Cols) is not int x || AxisIndex(p.Y, Rows) is not int y) return null;
        int i = y * Cols + x;
        return HideFirst && i == 0 ? null : i;
    }

    // The four-column Layer 3 view splits its eight rows only. Paint, gestures and preview
    // rings all use the same cell pitch and stop at the same central gutter.
    private double Divider(int count) => Headers && count >= 8 ? Gutter : 0;
    private double EndPadding => Headers ? Frame : 0;
    private double Extent(int count) => HeaderSize + Cell * count + Divider(count) + EndPadding;

    private int? AxisIndex(double position, int count)
    {
        double offset = position - HeaderSize;
        double split = count / 2 * Cell;
        if (offset >= split)
        {
            offset -= Divider(count);
            if (offset < split) return null;
        }
        return offset >= 0 && offset < count * Cell ? (int)(offset / Cell) : null;
    }

    internal Rect CellBounds(int index)
    {
        double Start(int i, int count) => HeaderSize + i * Cell + (i >= count / 2 ? Divider(count) : 0);
        return new Rect(Start(index % Cols, Cols), Start(index / Cols, Rows), Cell, Cell);
    }

    protected override Size MeasureOverride(Size available)
    {
        int fit = FitCols > 0 ? FitCols : Cols;
        if (FitWidth && fit > 0 && double.IsFinite(available.Width))
            Cell = Math.Max(0, (available.Width - HeaderSize - Divider(fit) - EndPadding) / fit);
        return new(Extent(Cols), Extent(Rows));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!Selectable) return;
        Focus();
        var point = e.GetCurrentPoint(this);
        if (IndexAt(point.Position) is not { } i) return;
        // A disabled swatch takes the click and does nothing with it — moving the ring there
        // would claim a paint colour that cannot be painted, and copying onto it would write a
        // colour nothing stores.
        if (IsDisabled?.Invoke(i) == true) return;
        if (CopyGestures && point.Properties.IsRightButtonPressed)
        {
            // The selection stays put, so one colour can be laid on swatch after swatch.
            if ((e.KeyModifiers & GradientKeys) != 0) GradientHere?.Invoke(this, i);
            else CopyHere?.Invoke(this, i);
            e.Handled = true;
            return;
        }
        Select(i);
        if (CopyGestures && (e.KeyModifiers & QuietSelectKeys) != 0) QuietSelect?.Invoke(this, i);
        else SelectionChanged?.Invoke(this, i);
    }

    private int hoverIndex = -1;

    /// <summary>Retarget the tooltip as the pointer crosses swatches. One tip on the control,
    /// rewritten on the way past, rather than 256 child controls to carry 256 tips.</summary>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        int i = IndexAt(e.GetPosition(this)) ?? -1;
        if (i == hoverIndex) return;
        hoverIndex = i;
        if (Describe is not null) ToolTip.SetTip(this, i >= 0 ? Describe(i) : null);
        HoverChanged?.Invoke(this, i);
        InvalidateVisual();          // the hover ring, and the index when it is shown
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (hoverIndex < 0) return;
        hoverIndex = -1;
        HoverChanged?.Invoke(this, -1);
        InvalidateVisual();
    }

    /// <summary>
    /// Runs of indices to PREVIEW as the survivors of a filter: each is ringed, and everything
    /// outside every run goes under the same veil a disabled swatch wears. For "here is what
    /// that toggle will keep" — pointing at a control and reading its effect off the grid beats
    /// pressing it and comparing two pictures from memory.
    ///
    /// Rings per RUN rather than one box round the lot, because the runs are the structure worth
    /// showing: eight groups of four is what layer 3's palette space is, and a single rectangle
    /// over rows 0-1 would say only "these thirty-two". Null = draw the grid plainly.
    /// </summary>
    /// <remarks><c>Label</c> is drawn in the run's FIRST swatch — for a run of four that is the
    /// only place a number fits, and it is where the eye already goes. The control does not know
    /// what a run means, so the caller names it.</remarks>
    public (int Start, int Count, string Label)[]? Preview
    {
        get => preview;
        set { preview = value; InvalidateVisual(); }
    }

    private (int Start, int Count, string Label)[]? preview;

    private bool InPreview(int i)
        => preview is null || preview.Any(p => i >= p.Start && i < p.Start + p.Count);
}
