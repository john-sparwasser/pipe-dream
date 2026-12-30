using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace PipeDream.Ui;

// MainWindow — the level bar's UberASM and Music drop-downs: what level code this level runs
// and which song it plays. Each is filled as it opens, so it always shows the project as it is. The
// UberASM window and Level Properties edit the same things in full.
public partial class MainWindow
{
    /// <summary>Toggle a level patch or exclude an inherited one without changing other levels.</summary>
    private void OnLevelUberOpening(object? sender, EventArgs e)
    {
        if (sender is not Flyout { Content: StackPanel panel } flyout) return;
        panel.Children.Clear();
        panel.Children.Add(Heading($"UberASM — level {session.LevelNum:X}"));
        if (!session.HasProject) { panel.Children.Add(Note("Open a project first.")); return; }

        var names = session.UberResourceNames;
        var mine = session.UberCalls("level", session.LevelNum);
        var inherited = session.UberCalls("level", UberEntry.All).Where(c => !c.Skip).Select(c => c.File).ToHashSet();
        var files = names.Keys.Where(p => p.StartsWith("level/")).Union(inherited).Union(mine.Select(c => c.File))
            .Where(session.HasUberFile).OrderBy(p => names.GetValueOrDefault(p, p)).ToList();
        if (files.Count == 0) panel.Children.Add(Note("No level code in this project."));
        // Rebuild from the opening snapshot so rechecking a patch restores its order and bytes.
        var changed = new Dictionary<string, bool>();
        foreach (string path in files)
        {
            bool shared = inherited.Contains(path);
            bool local = mine.Any(c => c.File == path && !c.Skip);
            bool useDefault = shared && !mine.Any(c => c.File == path && c.Skip);
            var box = new CheckBox { Content = names.GetValueOrDefault(path, path) + (shared ? " · All levels" : ""),
                                     IsChecked = local || useDefault };
            ToolTip.SetTip(box, path);
            box.IsCheckedChanged += (_, _) =>
            {
                bool enabled = box.IsChecked == true;
                if (enabled == (local || useDefault)) changed.Remove(path);
                else changed[path] = enabled;
                var calls = mine.Where(c => !changed.ContainsKey(c.File)).ToList();
                foreach (var (file, active) in changed)
                {
                    if (active && !inherited.Contains(file)) calls.Add(new UberCall { File = file });
                    if (!active && inherited.Contains(file)) calls.Add(new UberCall { File = file, Skip = true });
                }
                session.SetUberCalls("level", session.LevelNum, calls);
                UpdateTitle();
            };
            panel.Children.Add(box);
        }
        var manage = new Button { Content = "UberASM…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        manage.Click += (s, a) => { flyout.Hide(); OnUberAsm(s, a); };
        panel.Children.Add(manage);
    }

    /// <summary>A list of every song the level can play (the project's, or SMW's), the one it plays picked. Below it, the way to the
    /// songs themselves (ASM ▸ Music…).</summary>
    private void OnLevelMusicOpening(object? sender, EventArgs e)
    {
        if (sender is not Flyout { Content: StackPanel panel } flyout) return;
        panel.Children.Clear();
        if (session.LevelSong is { } now)
        {
            var choices = session.LevelSongChoices;
            var songs = new ComboBox { ItemsSource = choices.Select(c => c.Label).ToList(), SelectedIndex = choices.ToList().FindIndex(c => c.Song == now),
                                       HorizontalAlignment = HorizontalAlignment.Stretch };
            ToolTip.SetTip(songs, "Assign a number in Custom Music to use a project song here.");
            songs.SelectionChanged += (_, _) =>
            {
                if (songs.SelectedIndex < 0) return;
                session.SetLevelSong(choices[songs.SelectedIndex].Song);
                AdoptSession();
                UpdateTitle();
            };
            panel.Children.Add(songs);
        }
        else panel.Children.Add(Note("Open a level first."));
        // The songs are the project's, so without one there is nothing to open.
        var manage = new Button { Content = "Open Custom Music", IsEnabled = session.HasProject,
                                  HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        manage.Click += (s, a) => { flyout.Hide(); OnMusic(s, a); };
        panel.Children.Add(manage);
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = Avalonia.Media.FontWeight.SemiBold };

    private static TextBlock Note(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 320, FontSize = 12, Opacity = 0.75 };
        return t;
    }
}
