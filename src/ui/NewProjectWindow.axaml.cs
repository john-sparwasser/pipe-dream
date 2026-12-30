using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using PipeDream.Services;

namespace PipeDream.Ui;

/// <summary>Show the destination before creating anything. Cancel leaves the current project open.</summary>
public partial class NewProjectWindow : Window
{
    public string? ProjectName { get; private set; }
    private readonly string parent = "";
    private readonly TextBox entry;

    public NewProjectWindow()
    {
        AvaloniaXamlLoader.Load(this);
        entry = this.GetControl<TextBox>("ProjectEntry");
    }

    internal NewProjectWindow(string parent, string baseRom) : this()
    {
        this.parent = parent;
        entry.Text = Path.GetFileName(EditorSession.ProjectFolderFor(parent, baseRom));
        entry.TextChanged += (_, _) => CheckName();
        CheckName();
        Opened += (_, _) => { entry.Focus(); entry.SelectAll(); };
    }

    private string? CheckName()
    {
        var name = entry.Text?.Trim() ?? "";
        var problem = EditorSession.ProjectNameProblem(parent, name);
        var hint = this.GetControl<TextBlock>("Problem");
        hint.Text = problem;
        hint.IsVisible = problem is not null;
        this.GetControl<Button>("CreateButton").IsEnabled = problem is null;
        this.GetControl<TextBlock>("Destination").Text = problem is null ? Path.Combine(parent, name) : parent;
        return problem is null ? name : null;
    }

    private void OnCreate(object? sender, RoutedEventArgs e)
    {
        ProjectName = CheckName();
        if (ProjectName is not null) Close();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
