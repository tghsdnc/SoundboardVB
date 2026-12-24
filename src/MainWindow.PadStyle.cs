using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace SoundboardVB;

public sealed partial class MainWindow
{
    private static bool TryParseColor(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        string s = hex.Trim().TrimStart('#');
        if (s.Length == 6 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
        {
            color = Color.FromArgb(255, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
            return true;
        }
        if (s.Length == 8 && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
        {
            color = Color.FromArgb((byte)((argb >> 24) & 0xFF), (byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF));
            return true;
        }
        return false;
    }

    private static Brush? ParseBrush(string? hex) =>
        TryParseColor(hex, out var c) ? new SolidColorBrush(c) : null;

    private static VoiceEffectMode? SlotEffect(SoundSlotConfig slot) =>
        string.IsNullOrEmpty(slot.Effect) ? null : VoiceEffectCatalog.FromId(slot.Effect);

    /// <summary>Zero-dependency GPU-rendered outlined text using 8 offset stroke TextBlocks.</summary>
    private static UIElement CreateOutlinedText(
        string text,
        Brush? fill,
        Brush? stroke,
        double strokeThickness,
        int maxLines,
        double fontSize = 12,
        bool bold = false)
    {
        var grid = new Grid();
        if (stroke != null && strokeThickness > 0)
        {
            double d = Math.Clamp(strokeThickness, 0.5, 4.0);
            (double dx, double dy)[] offsets =
            {
                (-d, 0), (d, 0), (0, -d), (0, d),
                (-d * 0.7, -d * 0.7), (d * 0.7, -d * 0.7),
                (-d * 0.7, d * 0.7), (d * 0.7, d * 0.7)
            };
            foreach (var (dx, dy) in offsets)
            {
                grid.Children.Add(new TextBlock
                {
                    Text = text,
                    Foreground = stroke,
                    FontSize = fontSize,
                    FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = maxLines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = maxLines,
                    RenderTransform = new TranslateTransform { X = dx, Y = dy }
                });
            }
        }

        var top = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
            TextAlignment = TextAlignment.Center,
            TextWrapping = maxLines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = maxLines
        };
        if (fill != null) top.Foreground = fill;
        grid.Children.Add(top);
        return grid;
    }

    private UIElement BuildPadContent(SoundSlotConfig slot, string label)
    {
        var tags = new List<string>(2);
        if (!string.IsNullOrEmpty(slot.HotKey)) tags.Add("[" + slot.HotKey + "]");
        if (SlotEffect(slot) is VoiceEffectMode mode) tags.Add(_lang.EffectName(mode));
        bool hasTags = tags.Count > 0;

        var fill = ParseBrush(slot.TextColor);
        var stroke = ParseBrush(slot.OutlineColor);

        UIElement name = fill == null && stroke == null
            ? new TextBlock
            {
                Text = label,
                TextWrapping = hasTags ? TextWrapping.NoWrap : TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = hasTags ? 1 : 2
            }
            : CreateOutlinedText(
                label,
                fill,
                stroke,
                slot.OutlineThickness,
                hasTags ? 1 : 2);

        if (!hasTags) return name;

        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(name);
        panel.Children.Add(new TextBlock
        {
            Text = string.Join(" ", tags),
            FontSize = 9,
            FontWeight = FontWeights.Normal,
            Opacity = 0.65,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        return panel;
    }

    private void AddStyleMenuItems(MenuFlyout menu, int index)
    {
        var effectMenu = new MenuFlyoutSubItem { Text = _lang["MenuEffect"] };
        var choices = new List<VoiceEffectMode?> { null };
        choices.AddRange(VoiceEffectCatalog.AllModes.Select(m => (VoiceEffectMode?)m));
        foreach (var choice in choices)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = choice is VoiceEffectMode m ? _lang.EffectName(m) : _lang["EffectFollow"],
                Tag = choice?.ToString()
            };
            item.Click += (_, _) => SetSlotEffect(index, (string?)item.Tag);
            effectMenu.Items.Add(item);
        }

        menu.Opening += (_, _) =>
        {
            string? current = GetSlot(index)?.Effect;
            foreach (var obj in effectMenu.Items)
            {
                if (obj is ToggleMenuFlyoutItem ti)
                    ti.IsChecked = string.Equals((string?)ti.Tag, current, StringComparison.OrdinalIgnoreCase);
            }
        };

        var styleItem = new MenuFlyoutItem { Text = _lang["MenuStyle"] };
        styleItem.Click += async (_, _) => await PromptTextStyleAsync(index);

        menu.Items.Add(effectMenu);
        menu.Items.Add(styleItem);
    }

    private void SetSlotEffect(int index, string? effect)
    {
        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath))
        {
            StatusText.Text = _lang["HotKeyNeedAudio"];
            return;
        }

        slot.Effect = effect;
        SaveConfig();
        UpdatePadVisual(index);
    }

    private async Task PromptTextStyleAsync(int index)
    {
        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath))
        {
            StatusText.Text = _lang["HotKeyNeedAudio"];
            return;
        }

        var root = new StackPanel { Spacing = 8, MinWidth = 300 };
        var preview = new ContentControl
        {
            Height = 38,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        TextBox AddColorRow(string title, string? initial)
        {
            root.Children.Add(new TextBlock { Text = title });
            var box = new TextBox { Text = initial ?? string.Empty, Width = 92, Padding = new Thickness(6, 3, 6, 3) };
            var row = new WrapPanel();
            foreach (string hex in new[] { "", "#FFFFFF", "#000000", "#E53935", "#FB8C00", "#FDD835", "#43A047", "#1E88E5", "#8E24AA" })
            {
                var swatch = new Button
                {
                    Width = 24,
                    Height = 24,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 0, 3, 3),
                    Content = hex.Length == 0 ? "✕" : null
                };
                ToolTipService.SetToolTip(swatch, hex.Length == 0 ? _lang["DefaultStyle"] : hex);
                if (ParseBrush(hex) is Brush b) swatch.Background = b;
                swatch.Click += (_, _) => box.Text = hex;
                row.Children.Add(swatch);
            }
            row.Children.Add(box);
            root.Children.Add(row);
            return box;
        }

        var textBox = AddColorRow(_lang["TextColor"], slot.TextColor);
        var outlineBox = AddColorRow(_lang["OutlineColor"], slot.OutlineColor);

        root.Children.Add(new TextBlock { Text = _lang["OutlineWidth"] });
        var widthSlider = new Slider
        {
            Minimum = 0.5,
            Maximum = 4.0,
            StepFrequency = 0.5,
            Value = Math.Clamp(slot.OutlineThickness, 0.5, 4.0)
        };
        root.Children.Add(widthSlider);
        root.Children.Add(preview);

        var applyAll = new CheckBox { Content = _lang["ApplyAll"] };
        root.Children.Add(applyAll);

        void Refresh() => preview.Content = CreateOutlinedText(
            string.IsNullOrWhiteSpace(slot.Name) ? _lang["Unnamed"] : slot.Name,
            ParseBrush(textBox.Text),
            ParseBrush(outlineBox.Text),
            widthSlider.Value,
            1,
            fontSize: 16,
            bold: true);

        textBox.TextChanged += (_, _) => Refresh();
        outlineBox.TextChanged += (_, _) => Refresh();
        widthSlider.ValueChanged += (_, _) => Refresh();
        Refresh();

        var dialog = new ContentDialog
        {
            Title = _lang["MenuStyle"].TrimEnd('.'),
            Content = root,
            PrimaryButtonText = _lang["Ok"],
            CloseButtonText = _lang["Cancel"],
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var targets = applyAll.IsChecked == true
            ? _config.Slots.Where(s => !string.IsNullOrEmpty(s.FilePath)).ToList()
            : new List<SoundSlotConfig> { slot };
        foreach (var target in targets)
        {
            target.TextColor = ParseBrush(textBox.Text) == null ? null : textBox.Text.Trim();
            target.OutlineColor = ParseBrush(outlineBox.Text) == null ? null : outlineBox.Text.Trim();
            target.OutlineThickness = widthSlider.Value;
            UpdatePadVisual(target.Index);
        }
        SaveConfig();
    }
}
