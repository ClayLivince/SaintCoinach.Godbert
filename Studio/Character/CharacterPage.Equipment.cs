using Avalonia.Platform;
using Godbert.Controls;
using Slot = SaintCoinach.Xiv.EquipmentSlot;

namespace Godbert.Studio.Character;

sealed partial class CharacterPage
{
    static readonly (Slot Slot, string Placeholder)[] equipmentLayout =
    [
        (Slot.MainHand, "main_hand"),
        (Slot.Head, "head"),
        (Slot.Body, "body"),
        (Slot.Gloves, "gloves"),
        (Slot.Legs, "lower_body"),
        (Slot.Feet, "feet"),
        (Slot.OffHand, "off_hand"),
        (Slot.Ears, "ear"),
        (Slot.Neck, "neck"),
        (Slot.Wrists, "bracelet"),
        (Slot.FingerL, "rings"),
        (Slot.FingerR, "rings"),
    ];

    readonly Dictionary<string, Bitmap> placeholders = [];
    readonly Dictionary<Slot, Button> equipmentButtons = [];

    Slot selectedSlot = Slot.Body;

    void SelectEquipmentSlot(Slot target)
    {
        if (target == selectedSlot)
            return;
        equipmentButtons[selectedSlot].BorderBrush = Brushes.Transparent;
        selectedSlot = target;
        equipmentButtons[target].BorderBrush = Accent;
        FilterGear();
    }

    Control CreateEquipmentGrid()
    {
        var grid = new Grid
        {
            ColumnDefinitions = new("*,*,*,*,*,*"),
            RowDefinitions = new("Auto,Auto"),
            ColumnSpacing = 4,
            RowSpacing = 4,
        };
        foreach (var (target, placeholder) in equipmentLayout)
        {
            if (!placeholders.ContainsKey(placeholder))
            {
                using var image = AssetLoader.Open(new Uri($"avares://Godbert/res/{placeholder}"));
                placeholders.Add(placeholder, new Bitmap(image));
            }
            var button = CreateButton("", () => SelectEquipmentSlot(target));
            button.Tag = target;
            button.BorderThickness = new Thickness(2);
            button.BorderBrush = target == selectedSlot ? Accent : Brushes.Transparent;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.Padding = new Thickness(2);
            button.Height = 44;
            // Slot artwork is dark with transparent padding, including in dark mode.
            button.Background = new SolidColorBrush(Color.FromArgb(125, 214, 220, 230));
            button.CornerRadius = new CornerRadius(5);
            button.PointerPressed += (_, pointer) =>
            {
                if (!pointer.GetCurrentPoint(button).Properties.IsRightButtonPressed)
                    return;
                pointer.Handled = true;
                if (!current.Equipment.ContainsKey(target))
                    return;
                SelectEquipmentSlot(target);
                Equip(null);
            };
            Grid.SetRow(button, grid.Children.Count / grid.ColumnDefinitions.Count);
            Grid.SetColumn(button, grid.Children.Count % grid.ColumnDefinitions.Count);
            grid.Children.Add(button);
            equipmentButtons.Add(target, button);
        }
        RefreshEquipmentGrid();
        return grid;
    }

    void RefreshEquipmentGrid()
    {
        foreach (var (target, placeholder) in equipmentLayout)
        {
            var button = equipmentButtons[target];
            var garment = current.Equipment.GetValueOrDefault(target);
            Bitmap? icon = null;
            if (garment is { Id: > 0 })
            {
                try
                {
                    if (ClientSession.Tables.Item.TryGetRow(garment.Id, out var item))
                        icon = LoadThumbnail(item.Icon?.Id ?? 0);
                }
                catch (Exception error)
                    when (error is not (OperationCanceledException or OutOfMemoryException))
                {
                    // Older clients can have the model but lack a matching Item row or icon.
                }
            }
            button.Content = new Image
            {
                Source = icon ?? placeholders[placeholder],
                Stretch = Stretch.Uniform,
            };
            string key = CharacterBuilder.SlotName(target) ?? target.ToString();
            string title =
                garment == null ? $"{target} · {UiText.Character_EmptySlot}"
                : string.IsNullOrWhiteSpace(garment.Name) ? garment.ToString()
                : garment.Name;
            Avalonia.Automation.AutomationProperties.SetName(button, $"{target} {title}");
            var tooltip = VerticalStack(CreateLabel(title));
            int channels = DyeChannelCount(garment);
            if (channels >= 1)
                tooltip.Children.Add(DyeDescription(UiText.Character_Dye1, CharacterParameter.Dye + key));
            if (channels >= 2)
                tooltip.Children.Add(DyeDescription(UiText.Character_Dye2, CharacterParameter.Dye2 + key));
            ToolTip.SetTip(button, tooltip);
        }
    }
}
