using Avalonia;
using Avalonia.Input;
using Avalonia.Media;

namespace PipeDream.Ui;

/// <summary>
/// The camera view: the SNES screen as a probe dragged over the level, where it may go, what takes
/// hold of it, and how it draws. The rest of the canvas is in LevelView.cs.
/// </summary>
public partial class LevelView
{
    /// <summary>The camera view: the SNES screen and the bands the player is held in, drawn
    /// over the level wherever it has been dragged to. Off by default; the View menu and F3
    /// turn it on, as Lunar Magic's does.</summary>
    public bool ShowCamera { get; set; }

    /// <summary>The camera screen's top-left corner, in LEVEL pixels. It is a probe, so it goes
    /// where it is put rather than following the level: you drag it over the jump you are
    /// building and read what would be on screen. Snapped to 8, which is Lunar Magic's grid.
    ///
    /// Clamped on the way in rather than at each caller, so the menu's opening position and a
    /// drag cannot disagree about where the camera is allowed to be.</summary>
    public (int X, int Y) CameraAt
    {
        get => cameraAt;
        set => cameraAt = ClampCamera(value.X, value.Y);
    }
    private (int X, int Y) cameraAt;

    /// <summary>Where a camera drag took hold, as the offset from its corner — so the frame
    /// stays under the pointer rather than jumping its corner there.</summary>
    private (int X, int Y)? cameraGrab;

    /// <summary>Set for the length of one pointer move when the camera has claimed the cursor.</summary>
    private bool cameraCursor;

    /// <summary>
    /// The camera view: the visible screen as a dashed frame, and inside it the bands the scroll
    /// code holds the player in (CameraView). The frame is the drag handle — pressing INSIDE it
    /// still edits the level, so the probe can sit over what is being built without swallowing
    /// the clicks that build it.
    /// </summary>
    private void DrawCamera(DrawingContext ctx, double z)
    {
        var (cx, cy) = CameraAt;
        var screen = PixelRect(cx, cy, CameraView.ScreenWidth, CameraView.ScreenHeight, z);

        // The bands first, so the frame reads as the outer edge rather than being cut by them.
        foreach (var b in CameraView.Bands)
            Overlay.CameraBand(ctx, b.Vertical
                ? PixelRect(cx + b.From, cy, b.To - b.From, CameraView.ScreenHeight, z)
                : PixelRect(cx, cy + b.From, CameraView.ScreenWidth, b.To - b.From, z),
                b.Vertical, b.LookAhead);
        Overlay.CameraScreen(ctx, screen);

        // The two columns sprites load from, outside the frame on the side the screen would be
        // heading. A vertical level runs the same offsets up and down instead.
        if (Vertical)
        {
            var (above, below) = CameraView.SpawnRows(cy);
            Overlay.CameraSpawn(ctx, PixelRect(cx, above, CameraView.ScreenWidth, CameraView.SpawnColumn, z));
            Overlay.CameraSpawn(ctx, PixelRect(cx, below, CameraView.ScreenWidth, CameraView.SpawnColumn, z));
        }
        else
        {
            var (left, right) = CameraView.SpawnColumns(cx);
            Overlay.CameraSpawn(ctx, PixelRect(left, cy, CameraView.SpawnColumn, CameraView.ScreenHeight, z));
            Overlay.CameraSpawn(ctx, PixelRect(right, cy, CameraView.SpawnColumn, CameraView.ScreenHeight, z));
        }
    }

    /// <summary>
    /// Keep the camera on screens the game can actually show. The bottom stops a whole tile
    /// short of the level's last row: the game never scrolls that row into view — only its top
    /// line of pixels is ever on screen, which is what Lunar Magic's "Allow viewing full bottom
    /// row of tiles" exists to change — so a probe that reached it would be describing a screen
    /// nobody sees.
    /// </summary>
    private (int X, int Y) ClampCamera(int x, int y)
    {
        int maxY = Source is { } src && src.PxH > 0
            ? Math.Max(0, src.PxH - CameraView.ScreenHeight - 16) : 0;
        return (Math.Max(0, x), Math.Clamp(y, 0, maxY));
    }

    /// <summary>
    /// Where a press takes hold of the camera view. Two ways, because they answer different
    /// moments: the FRAME grabs bare, so the probe can be nudged without a modifier, and holding
    /// Alt — or Cmd, which is what reaches a Mac when the window server has taken Option —
    /// grabs it ANYWHERE inside, which is how Lunar Magic moves it and what you want once the
    /// frame is off screen or sitting under the object you are looking at.
    ///
    /// Those modifiers mean other things on this canvas: Alt+left is the eyedropper and Cmd+left
    /// adds to a selection. Both keep their meaning everywhere the camera is not — it has to be
    /// showing AND the pointer inside it before either one moves it instead.
    /// </summary>
    private bool CameraGrab(Point p, KeyModifiers mods)
    {
        if (!ShowCamera) return false;
        var r = PixelRect(CameraAt.X, CameraAt.Y, CameraView.ScreenWidth, CameraView.ScreenHeight, Zoom);
        if (Hotkeys.AltOrCmd(mods)) return r.Contains(p);
        const double grab = 5;                       // screen pixels, so it is reachable at any zoom
        return r.Inflate(grab).Contains(p) && !r.Deflate(grab).Contains(p);
    }
}
