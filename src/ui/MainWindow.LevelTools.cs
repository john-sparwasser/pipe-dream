using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;

namespace PipeDream.Ui;

// The level's three tabs move together. MainWindow.Drawer.cs owns their selection,
// the other modes' panels and the width of the docked drawer.
public partial class MainWindow
{
    private Window? toolsWindow;
    private bool toolsCollapsed;

    private void ShowLevelTools(bool levelMode)
    {
        bool detached = toolsWindow is not null;
        drawer.IsVisible = !levelMode || (!toolsCollapsed && !detached);
        this.GetControl<Button>("RestoreTools").IsVisible = levelMode && !drawer.IsVisible;
        this.GetControl<TextBlock>("RestoreToolsLabel").Text = detached ? "Dock tools" : "Show tools";
        this.GetControl<Button>("DetachTools").IsVisible = !detached;
        this.GetControl<Button>("MinimizeTools").IsVisible = !detached;
        this.GetControl<Button>("DockTools").IsVisible = detached;

        if (toolsWindow is not { } window) return;
        if (levelMode && !window.IsVisible) window.Show(this);
        if (!levelMode && window.IsVisible) window.Hide();
    }

    private void OnMinimizeTools(object? sender, RoutedEventArgs e)
    {
        toolsCollapsed = true;
        ShowLevelTools(true);
    }

    private void OnDetachTools(object? sender, RoutedEventArgs e)
    {
        if (toolsWindow is not null) return;
        var tools = this.GetControl<DockPanel>("LevelTools");
        var host = this.GetControl<Panel>("DrawerPanels");
        var window = new Window
        {
            Title = "Tiles, Sprites and Objects", Icon = Icon, Background = drawer.Background,
            RequestedThemeVariant = RequestedThemeVariant,
            Width = drawer.Bounds.Width, Height = drawer.Bounds.Height,
            MinWidth = DrawerRange(Pane.Level).Min, MaxWidth = DrawerCeiling, MinHeight = 200,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Position = tools.PointToScreen(new Point(0, 0)),
        };
        var bars = new Uri("avares://PipeDream/ui/EditorBars.axaml");
        window.Styles.Add(new StyleInclude(bars) { Source = bars });
        MiddlePan.Attach(window);
        window.AddHandler(PointerWheelChangedEvent, DrawerWheel, RoutingStrategies.Tunnel);

        // Move the live controls so brushes, filters and catalog selections survive docking.
        host.Children.Remove(tools);
        window.Content = tools;
        toolsWindow = window;
        window.Closed += (_, _) =>
        {
            window.Content = null;
            host.Children.Add(tools);
            toolsWindow = null;
            ShowLevelTools(paletteTabs.IsVisible);
        };
        ShowLevelTools(true);
    }

    private void OnRestoreTools(object? sender, RoutedEventArgs e)
    {
        if (toolsWindow is { } window) window.Close();
        else
        {
            toolsCollapsed = false;
            ShowLevelTools(true);
        }
    }
}
