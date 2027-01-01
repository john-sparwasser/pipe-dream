using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PipeDream.Ui;

// The drawer edits the next placement. The status bar edits the sprites on
// the canvas. MainWindow.Level.cs refreshes the latter after edits and undo.
public partial class MainWindow
{
    private ComboBox nextBits = null!, selectedBits = null!;
    private TextBlock nextLabel = null!, selectedLabel = null!;
    private Button nextData = null!, selectedData = null!;
    private StackPanel spriteSelectionBar = null!;
    private bool syncingBits;
    private readonly Dictionary<int, byte[]?> placementBytes = [];

    private void WireSpriteControls()
    {
        nextLabel = this.GetControl<TextBlock>("NextBitsLabel");
        selectedLabel = this.GetControl<TextBlock>("SelectedBitsLabel");
        nextBits = this.GetControl<ComboBox>("NextSpriteBits");
        selectedBits = this.GetControl<ComboBox>("SelectedSpriteBits");
        nextData = this.GetControl<Button>("NextSpriteData");
        selectedData = this.GetControl<Button>("SelectedSpriteData");
        spriteSelectionBar = this.GetControl<StackPanel>("SpriteSelectionBar");

        spriteList.SelectionChanged += (_, _) =>
        {
            if (spriteList.SelectedItem is CatalogRow it) ArmSprite(it.Number, it.Item.Extra, it.Item.ExtraBytes);
            else ArmSprite(-1, 0, null);
        };
        nextBits.SelectionChanged += (_, _) =>
        {
            int extra = nextBits.SelectedIndex, n = canvas.CatalogSprite;
            if (syncingBits || extra < 0 || n < 0 || session.Sprites is not { } sp) return;
            // A shorter record must not erase the preset if the user switches back.
            var old = canvas.CatalogSpriteData;
            placementBytes[old.Extra] = old.Bytes;
            canvas.CatalogSpriteData = (extra, placementBytes.TryGetValue(extra, out var saved)
                ? saved : sp.BytesFor(extra, n, old.Bytes));
        };
        selectedBits.SelectionChanged += (_, _) =>
        {
            if (syncingBits || session.Sprites is not { } sp || !sp.SetSelectedExtraBits(selectedBits.SelectedIndex)) return;
            SpriteDataChanged();
        };
    }

    private void ArmSprite(int number, int extra, byte[]? bytes)
    {
        placementBytes.Clear();
        canvas.CatalogSprite = number;
        canvas.CatalogSpriteData = (extra, bytes);
        nextData.Content = number >= 0 ? $"Next ${number:X2}…" : "Insert…";
        nextBits.IsEnabled = number >= 0;
        ShowBits(nextBits, number, number >= 0 ? extra : -1);
    }

    private async void OnNextSpriteData(object? sender, RoutedEventArgs e)
    {
        if (session.Sprites is not { } sp) return;
        var (extra, bytes) = canvas.CatalogSpriteData;
        var sprite = SpriteEdit.At(Math.Max(0, canvas.CatalogSprite), extra, 0, 0, false, bytes);
        var dlg = new SpriteDataWindow(sprite, sp, placing: true);
        await dlg.ShowDialog(sender == nextData && TopLevel.GetTopLevel(nextData) is Window owner ? owner : this);
        if (dlg.Applied is not { } d) return;
        if (d.Number != canvas.CatalogSprite)
            spriteList.SelectedItem = spriteList.ItemsSource?.Cast<CatalogRow>()
                .FirstOrDefault(i => i.Number == d.Number && i.Item.Extra == d.Extra);
        ArmSprite(d.Number, d.Extra, d.ExtraBytes);
    }

    private void RefreshSpriteSelection()
    {
        if (modeLevel.IsChecked != true || canvas.Mode != LevelView.EditMode.Sprites ||
            session.Sprites is not { Selection.Count: > 0 } sp)
        {
            spriteSelectionBar.IsVisible = false;
            return;
        }

        var records = sp.Sprites.Sprites;
        var first = records[sp.Selection.First()];
        bool single = sp.Selection.Count == 1;
        int number = sp.Selection.All(i => records[i].Number == first.Number) ? first.Number : -1;
        int extra = sp.Selection.All(i => records[i].Extra == first.Extra) ? first.Extra : -1;
        spriteSelectionBar.IsVisible = true;
        selectedData.IsEnabled = single;
        selectedData.Content = single ? $"Selected ${number:X2}…" : $"{sp.Selection.Count} selected";
        ShowBits(selectedBits, number, extra);
    }

    private void ShowBits(ComboBox box, int number, int extra)
    {
        syncingBits = true;
        SpriteDataWindow.ShowBits(box, box == nextBits ? nextLabel : selectedLabel, session.Sprites, number, extra);
        syncingBits = false;
    }

    private async void OnSpriteData(object? sender, RoutedEventArgs e)
    {
        if (session.Sprites is not { Selection.Count: 1 } sp) return;
        int i = sp.Selection.First();
        var dlg = new SpriteDataWindow(sp.Sprites.Sprites[i], sp);
        await dlg.ShowDialog(this);
        if (dlg.Applied is { } d && sp.SetData(i, d.Number, d.Extra, d.ExtraBytes)) SpriteDataChanged();
    }

    private void SpriteDataChanged()
    {
        session.RefreshSprites();
        PushSpritePixels();
        UpdateTitle();
        canvas.Focus();
    }
}
