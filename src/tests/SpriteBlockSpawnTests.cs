using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PipeDream.Ui;
using Xunit;

namespace PipeDream.Tests;

public class SpriteBlockSpawnTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void previews_follow_explicit_contents_even_in_the_same_column(bool vertical)
    {
        var edit = new SpriteEdit(new(), null, vertical) { UsesSpriteProperties = true };
        foreach (int number in new[] { 0x4C, 0x83, 0x84 })
            for (byte value = 0; value < 4; value++)
                edit.Place(number, 7, edit.Sprites.Sprites.Count + 2, value & 1, [value]);

        Assert.Equal([0x15, 0x0F, 0x00, 0x04, 0x21, 0x75, 0x77, 0x78, 0x21, 0x75, 0x77, 0x78],
            edit.BlockSpawns().Select(b => b.Number));
        edit.Selection.Add(4);
        edit.MoveSelected(2, 1);
        Assert.Equal((144, 111, 0x21), edit.BlockSpawns().ElementAt(4));
        edit.SetSelectedVariant(3);
        Assert.Equal((144, 111, 0x78), edit.BlockSpawns().ElementAt(4));
        edit.Undo();
        Assert.Equal((144, 111, 0x21), edit.BlockSpawns().ElementAt(4));
    }

    [Fact]
    public void unpatched_blocks_follow_the_physical_column_and_skip_custom_sprites()
    {
        var edit = new SpriteEdit(new(), null, true);
        edit.Place(0x4C, 18, 5);
        edit.Place(0x83, 19, 8);
        edit.Place(0x84, 20, 9);
        edit.Place(0x4C, 21, 10, 2, [1]);
        edit.Place(0x83, 22, 11, 3, [2]);
        edit.Place(0x84, 23, 12, 2);
        edit.Place(0x9D, 24, 13);
        Assert.Equal([(288, 80, 0x00), (304, 127, 0x78), (320, 143, 0x21)], edit.BlockSpawns());
    }

    [AvaloniaFact]
    public void a_hidden_sprite_does_not_draw_contents_and_tile_previews_still_work()
    {
        var edit = new SpriteEdit(new(), null, false) { UsesSpriteProperties = true };
        edit.Place(0x4C, 3, 2, 0, [1]);
        edit.Place(0x83, 6, 3, 2, [2]);
        edit.Place(0x84, 64, 1, 0, [3]); // outside the viewport
        var bitmap = new LevelBitmap();
        bitmap.SetImages([new uint[128 * 96], null, null, null], 128, 96, 0);
        var view = new LevelView { Source = bitmap, Sprites = edit, Zoom = 1, ShowSprites = false };
        var window = new Window { Width = 128, Height = 96, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var requested = new List<int>();
        view.TileAt = (x, y) => x == 1 && y == 1 ? 0x11B : 0;
        view.Spawns = new SpawnOverlay(tile => tile == 0x11B ? 0x21 : null,
            number => { requested.Add(number); return new uint[32 * 32]; });
        using var surface = new RenderTargetBitmap(new PixelSize(128, 96), new Vector(96, 96));
        void Draw()
        {
            using var ctx = surface.CreateDrawingContext();
            view.Render(ctx);
        }
        Draw();
        Assert.Equal([0x21], requested);
        view.ShowSprites = true;
        Draw();
        Assert.Equal([0x21, 0x0F], requested);
        edit.Selection.Add(0);
        edit.SetSelectedVariant(0);
        view.Spawns = null;
        Draw();
        Assert.Equal([0x21, 0x0F], requested);
        window.Close();
    }
}
