using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PipeDream.Ui;
using Xunit;

namespace PipeDream.Ui.Tests;

/// <summary>The selection border outside the canvases: on the picked rows' pictures, and never a
/// reason for a closed window to stay in memory.</summary>
public class SelectionBoxTests
{
    [AvaloniaFact]
    public void a_list_row_shows_the_border_only_while_it_is_selected()
    {
        var list = new ListBox { ItemsSource = new[] { SelectionBox.Over(new Border()), SelectionBox.Over(new Border()) } };
        var w = new Window { Content = list };
        w.Show();
        bool[] Shown() { Dispatcher.UIThread.RunJobs(); return [.. list.GetVisualDescendants().OfType<SelectionBox>().Select(b => b.IsVisible)]; }

        Assert.Equal([false, false], Shown());
        list.SelectedIndex = 1;
        Assert.Equal([false, true], Shown());
        list.SelectedIndex = 0;
        Assert.Equal([true, false], Shown());
        w.Close();
    }

    [AvaloniaFact]
    public void a_closed_window_is_let_go_by_the_march()
    {
        int before = Overlay.Followers;
        var w = new Window { Content = new Panel { Children = { new SelectionBox(), new TilemapView(), new GfxCanvasView() } } };
        w.Show();
        Assert.Equal(before + 3, Overlay.Followers);
        w.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before, Overlay.Followers);
    }
}
