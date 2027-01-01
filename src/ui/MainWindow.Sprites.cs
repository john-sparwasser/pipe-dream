using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PipeDream.Ui;

// The drawer edits the next placement. The status bar edits the sprites on
// the canvas. MainWindow.Level.cs refreshes the latter after edits and undo.
public partial class MainWindow
{
    private SpriteFields nextFields = null!, selectedFields = null!;
    private Button nextData = null!, selectedData = null!;
    private StackPanel spriteSelectionBar = null!;
    private readonly Dictionary<int, byte[]?> placementBytes = [];

    private void WireSpriteControls()
    {
        nextFields = new(this, "Next");
        selectedFields = new(this, "Selected");
        nextData = this.GetControl<Button>("NextSpriteData");
        selectedData = this.GetControl<Button>("SelectedSpriteData");
        spriteSelectionBar = this.GetControl<StackPanel>("SpriteSelectionBar");

        spriteList.SelectionChanged += (_, _) =>
        {
            if (spriteList.SelectedItem is CatalogRow it) ArmSprite(it.Number, it.Item.Extra, it.Item.ExtraBytes);
            else ArmSprite(-1, 0, null);
        };
        nextFields.ExtraChanged += ChangePlacementBit;
        nextFields.VariantChanged += value => canvas.CatalogSpriteData = (canvas.CatalogSpriteData.Extra, [value]);
        nextFields.WireInlineBytes(bytes => canvas.CatalogSpriteData = (canvas.CatalogSpriteData.Extra, bytes));
        selectedFields.ExtraChanged += extra =>
        {
            if (session.Sprites?.SetSelectedExtraBits(extra) == true) SpriteDataChanged();
        };
        selectedFields.VariantChanged += value =>
        {
            if (session.Sprites?.SetSelectedVariant(value) == true) SpriteDataChanged();
        };
        selectedFields.WireInlineBytes(bytes =>
        {
            if (session.Sprites?.SetSelectedBytes(bytes) == true) SpriteDataChanged(focusCanvas: false);
        });
    }

    private void ChangePlacementBit(int extra)
    {
        int n = canvas.CatalogSprite;
        if (n < 0 || session.Sprites is not { } sp) return;
        // A shorter record must not erase the preset if the user switches back.
        var old = canvas.CatalogSpriteData;
        placementBytes[old.Extra] = old.Bytes;
        var bytes = placementBytes.TryGetValue(extra, out var saved) ? saved : sp.BytesFor(extra, n, old.Bytes);
        canvas.CatalogSpriteData = (extra, bytes);
        nextFields.Show(sp, n, extra, bytes, extra >= 2 && n != Sprite.GoalTape);
    }

    private void ArmSprite(int number, int extra, byte[]? bytes)
    {
        placementBytes.Clear();
        if (session.Sprites?.UsesSpriteProperties == true && SpriteProperties.UsesByte(number, extra))
            bytes ??= [0];
        canvas.CatalogSprite = number;
        canvas.CatalogSpriteData = (extra, bytes);
        nextData.Content = number >= 0 ? $"Next ${number:X2}…" : "Insert…";
        nextFields.Show(session.Sprites, number, extra, bytes, extra >= 2 && number != Sprite.GoalTape);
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
        bool custom = sp.Selection.All(i => records[i].HasCustomBit);
        bool mixedBytes = sp.Selection.Any(i => !records[i].ExtraBytes.AsSpan().SequenceEqual(first.ExtraBytes));
        // Do not reinterpret a custom record as the vanilla sprite at the same number.
        if (!custom && sp.Selection.Any(i => records[i].HasCustomBit)) number = -1;
        if (sp.UsesSpriteProperties && SpriteProperties.UsesByte(number, first.Extra))
            extra = mixedBytes ? -1 : first.Extra;
        spriteSelectionBar.IsVisible = true;
        selectedData.IsEnabled = single;
        selectedData.Content = single ? $"Selected ${number:X2}…" : $"{sp.Selection.Count} selected";
        selectedFields.Show(sp, number, extra, first.ExtraBytes, custom, mixedBytes);
    }

    private async void OnSpriteData(object? sender, RoutedEventArgs e)
    {
        if (session.Sprites is not { Selection.Count: 1 } sp) return;
        int i = sp.Selection.First();
        var dlg = new SpriteDataWindow(sp.Sprites.Sprites[i], sp);
        await dlg.ShowDialog(this);
        if (dlg.Applied is { } d && sp.SetData(i, d.Number, d.Extra, d.ExtraBytes)) SpriteDataChanged();
    }

    private void SpriteDataChanged(bool focusCanvas = true)
    {
        session.RefreshSprites();
        PushSpritePixels();
        UpdateTitle();
        if (focusCanvas) canvas.Focus();
    }
}
