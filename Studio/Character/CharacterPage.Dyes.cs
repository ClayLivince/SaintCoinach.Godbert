using Avalonia.Controls.Shapes;
using Godbert.Controls;
using Slot = SaintCoinach.Xiv.EquipmentSlot;

namespace Godbert.Studio.Character;

sealed partial class CharacterPage
{
    sealed record DyeChoice(int Id, string Name, byte Shade, byte SubOrder, Color Color);

    DyeChoice[] palette = [];
    readonly Button primaryDye = new();
    readonly Button secondaryDye = new();
    readonly Grid dyeControls = new() { ColumnDefinitions = new("*,*"), ColumnSpacing = 8 };

    DyeChoice[] ReadDyePalette(CancellationToken token)
    {
        var choices = new List<DyeChoice>();
        try
        {
            foreach (var stain in ClientSession.Tables.Stain)
            {
                token.ThrowIfCancellationRequested();
                if (stain.RowId is <= 0 or >= 255)
                    continue;
                string name = stain.Name.ToString();
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                var rgb = stain.Color;
                choices.Add(
                    new(stain.RowId, name, stain.Shade, stain.SubOrder, Color.FromRgb(rgb.R, rgb.G, rgb.B))
                );
            }
        }
        catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
        {
            Workspace.Settings.Log(error.Message);
        }
        return choices
            .OrderBy(choice => choice.Shade)
            .ThenBy(choice => choice.SubOrder)
            .ThenBy(choice => choice.Id)
            .ToArray();
    }

    int DyeChannelCount(Garment? garment)
    {
        if (garment is not { Id: > 0 })
            return 0;
        try
        {
            if (ClientSession.Tables.Item.TryGetRow(garment.Id, out var item))
                return Math.Min(2, (int)item.DyeCount);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A partial client can lack the Item definition for this model.
        }
        return 0;
    }

    Control CreateDyeControls()
    {
        void AddChannel(Button button, string label, string prefix, int column)
        {
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            ToolTip.SetTip(button, label);
            Avalonia.Automation.AutomationProperties.SetName(button, label);
            var flyout = new Flyout();
            flyout.Opening += (_, _) =>
            {
                if (CharacterBuilder.SlotName(selectedSlot) is { } key)
                    flyout.Content = CreateDyePalette(flyout, prefix + key, selectedSlot);
            };
            button.Flyout = flyout;
            Grid.SetColumn(button, column);
            dyeControls.Children.Add(button);
        }
        AddChannel(primaryDye, UiText.Character_Dye1, CharacterParameter.Dye, 0);
        AddChannel(secondaryDye, UiText.Character_Dye2, CharacterParameter.Dye2, 1);
        return dyeControls;
    }

    void UpdateDyeControls(Slot target)
    {
        int channels = DyeChannelCount(current.Equipment.GetValueOrDefault(target));
        dyeControls.IsVisible = channels > 0;
        primaryDye.IsVisible = channels >= 1;
        secondaryDye.IsVisible = channels >= 2;
        Grid.SetColumnSpan(primaryDye, channels == 1 ? 2 : 1);
        string? key = CharacterBuilder.SlotName(target);
        if (channels >= 1)
            primaryDye.Content = DyeDescription(UiText.Character_Dye1, CharacterParameter.Dye + key);
        if (channels >= 2)
            secondaryDye.Content = DyeDescription(UiText.Character_Dye2, CharacterParameter.Dye2 + key);
    }

    Control DyeDescription(string label, string parameter)
    {
        int id = current.Parameters.GetValueOrDefault(parameter);
        var choice = palette.FirstOrDefault(dye => dye.Id == id);
        string name = choice?.Name ?? (id == 0 ? UiText.Common_None : $"#{id}");
        var sample = new Ellipse
        {
            Width = 12,
            Height = 12,
            Fill = choice == null ? Brushes.Transparent : new SolidColorBrush(choice.Color),
            Stroke = Muted,
            StrokeThickness = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return GridWithColumns("12,*", sample, CreateLabel($"{label} \u00B7 {name}"));
    }

    Control CreateDyePalette(Flyout flyout, string parameter, Slot target)
    {
        int selected = current.Parameters.GetValueOrDefault(parameter);
        void ApplyDye(int id)
        {
            flyout.Hide();
            if (target != selectedSlot || selected == id)
                return;
            current.Parameters[parameter] = id;
            UpdateDyeControls(target);
            RefreshEquipmentGrid();
            Refresh();
        }

        var reset = CreateButton(UiText.Common_None, () => ApplyDye(0), selected == 0);
        var groups = new StackPanel { Spacing = 8, Width = 312 };
        foreach (var shade in palette.GroupBy(choice => choice.Shade))
        {
            var row = new WrapPanel();
            foreach (var choice in shade)
            {
                var swatch = CreateButton("", () => ApplyDye(choice.Id));
                swatch.Width = swatch.Height = 26;
                swatch.MinWidth = swatch.MinHeight = 0;
                swatch.Padding = new Thickness(1);
                swatch.BorderThickness = new Thickness(2);
                swatch.BorderBrush = selected == choice.Id ? Accent : Brushes.Transparent;
                swatch.Content = new Border
                {
                    Width = 20,
                    Height = 20,
                    CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush(choice.Color),
                };
                ToolTip.SetTip(swatch, choice.Name);
                Avalonia.Automation.AutomationProperties.SetName(swatch, choice.Name);
                row.Children.Add(swatch);
            }
            groups.Children.Add(row);
        }
        return VerticalStack(reset, new ScrollViewer { MaxHeight = 390, Content = groups });
    }
}
