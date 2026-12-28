using Avalonia.Controls;
using Avalonia.Threading;
using PipeDream.Ui;
using Xunit;

namespace PipeDream.Tests;

/// <summary>The level bar's UberASM and Music drop-downs (ui/MainWindow.LevelExtras.cs).</summary>
public class LevelExtrasTests
{
    private static (MainWindow W, Services.EditorSession S)? Open()
    {
        if (PreppedRom.Path is not { } path) return null;
        Program.RomPath = path;
        var w = new MainWindow();
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var s = (Services.EditorSession)typeof(MainWindow)
            .GetField("session", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        return (w, s);
    }

    private static StackPanel Drop(MainWindow w, string button)
    {
        var b = w.GetControl<Button>(button);
        var flyout = (Flyout)b.Flyout!;
        flyout.ShowAt(b);
        Dispatcher.UIThread.RunJobs();
        return (StackPanel)flyout.Content!;
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void the_music_drop_down_picks_the_levels_song()
    {
        if (Open() is not var (w, s)) return;
        var panel = Drop(w, "LevelMusicButton");
        var songs = Assert.Single(panel.Children.OfType<ComboBox>());
        Assert.Equal(8, songs.ItemCount);                       // no project to keep another song in: the header's eight
        var choices = s.LevelSongChoices;
        Assert.Equal(s.LevelSong, choices[songs.SelectedIndex].Song);
        int other = (songs.SelectedIndex + 1) % 8;
        songs.SelectedIndex = other;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(choices[other].Song, s.LevelSong);
        // Below the list, the way to the project's songs: nothing to open without a project.
        var open = Assert.IsType<Button>(panel.Children[^1]);
        Assert.Equal("Open Custom Music", open.Content);
        Assert.Equal(s.HasProject, open.IsEnabled);
        w.Close();
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public void the_uberasm_drop_down_wants_a_project()
    {
        if (Open() is not var (w, _)) return;
        var panel = Drop(w, "LevelUberButton");
        Assert.Contains(panel.Children.OfType<TextBlock>(), t => t.Text == "Open a project first.");
        w.Close();
    }
}
