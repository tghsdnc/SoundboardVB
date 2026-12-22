using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SoundboardVB;

/// <summary>Centered label with an outline; WPF's TextBlock cannot stroke glyphs.</summary>
public sealed class OutlinedText : FrameworkElement
{
    public string Text { get; init; } = string.Empty;
    public Brush Fill { get; init; } = Brushes.Black;
    public Brush? Stroke { get; init; }
    public double StrokeThickness { get; init; }
    public int MaxLines { get; init; } = 2;

    private FormattedText Build(double width)
    {
        var text = new FormattedText(
            Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(TextElement.GetFontFamily(this), TextElement.GetFontStyle(this),
                TextElement.GetFontWeight(this), TextElement.GetFontStretch(this)),
            TextElement.GetFontSize(this), Fill, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            TextAlignment = TextAlignment.Center,
            MaxLineCount = MaxLines,
            Trimming = TextTrimming.CharacterEllipsis
        };
        if (width > 0 && !double.IsInfinity(width)) text.MaxTextWidth = width;
        return text;
    }

    protected override Size MeasureOverride(Size available)
    {
        var text = Build(available.Width);
        double width = double.IsInfinity(available.Width) ? text.Width : available.Width;
        return new Size(width, text.Height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var geometry = Build(ActualWidth).BuildGeometry(new Point(0, 0));
        if (Stroke != null && StrokeThickness > 0)
        {
            // Stroke first, fill on top, so only the outer half of the pen stays visible.
            dc.DrawGeometry(null, new Pen(Stroke, StrokeThickness * 2) { LineJoin = PenLineJoin.Round }, geometry);
        }
        dc.DrawGeometry(Fill, null, geometry);
    }
}

public partial class MainWindow
{
    private static Brush? ParseBrush(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex.Trim()));
            brush.Freeze();
            return brush;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static VoiceEffectMode? SlotEffect(SoundSlotConfig slot) =>
        string.IsNullOrEmpty(slot.Effect) ? null : VoiceEffectCatalog.FromId(slot.Effect);

    /// <summary>Pad content: name (optionally colored/outlined) plus a small hotkey / effect line.</summary>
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
                TextTrimming = TextTrimming.CharacterEllipsis
            }
            : new OutlinedText
            {
                Text = label,
                Fill = fill ?? SystemColors.ControlTextBrush,
                Stroke = stroke,
                StrokeThickness = slot.OutlineThickness,
                MaxLines = hasTags ? 1 : 2
            };

        if (!hasTags) return name;

        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(name);
        panel.Children.Add(new TextBlock
        {
            Text = string.Join(" ", tags),
            FontSize = 9,
            FontWeight = FontWeights.Normal,
            Foreground = SystemColors.GrayTextBrush,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        return panel;
    }

    private void AddStyleMenuItems(ContextMenu menu, int index)
    {
        var effectMenu = new MenuItem { Header = _lang["MenuEffect"] };
        var choices = new List<VoiceEffectMode?> { null };
        choices.AddRange(VoiceEffectCatalog.AllModes.Select(m => (VoiceEffectMode?)m));
        foreach (var choice in choices)
        {
            var item = new MenuItem
            {
                Header = choice is VoiceEffectMode m ? _lang.EffectName(m) : _lang["EffectFollow"],
                Tag = choice?.ToString()
            };
            item.Click += (_, _) => SetSlotEffect(index, (string?)item.Tag);
            effectMenu.Items.Add(item);
        }
        effectMenu.SubmenuOpened += (_, _) =>
        {
            string? current = GetSlot(index)?.Effect;
            foreach (MenuItem item in effectMenu.Items)
                item.IsChecked = string.Equals((string?)item.Tag, current, StringComparison.OrdinalIgnoreCase);
        };

        var styleItem = new MenuItem { Header = _lang["MenuStyle"] };
        styleItem.Click += (_, _) => PromptTextStyle(index);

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

        slot.Effect = effect;   // applies from the next playback
        SaveConfig();
        UpdatePadVisual(index);
    }

    private void PromptTextStyle(int index)
    {
        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath))
        {
            StatusText.Text = _lang["HotKeyNeedAudio"];
            return;
        }

        var dialog = new Window
        {
            Title = _lang["MenuStyle"].TrimEnd('.'),
            Width = 330,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Owner = this
        };
        var root = new StackPanel { Margin = new Thickness(12) };
        var preview = new ContentControl { Height = 36, FontSize = 16, FontWeight = FontWeights.Bold };

        TextBox AddColorRow(string title, string? initial)
        {
            root.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 3) });
            var box = new TextBox { Text = initial ?? string.Empty, Width = 80 };
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (string hex in new[] { "", "#FFFFFF", "#000000", "#E53935", "#FB8C00", "#FDD835", "#43A047", "#1E88E5", "#8E24AA" })
            {
                var swatch = new Button
                {
                    Width = 22,
                    Height = 22,
                    Margin = new Thickness(0, 0, 3, 0),
                    Content = hex.Length == 0 ? "✕" : null,
                    ToolTip = hex.Length == 0 ? _lang["DefaultStyle"] : hex
                };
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
        var width = new Slider
        {
            Minimum = 0.5, Maximum = 4, TickFrequency = 0.5, IsSnapToTickEnabled = true,
            Value = slot.OutlineThickness, Margin = new Thickness(0, 0, 0, 8)
        };
        root.Children.Add(width);
        root.Children.Add(preview);

        var applyAll = new CheckBox { Content = _lang["ApplyAll"], Margin = new Thickness(0, 6, 0, 10) };
        root.Children.Add(applyAll);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = _lang["Ok"], Width = 70, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
        var cancel = new Button { Content = _lang["Cancel"], Width = 70, IsCancel = true };
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        dialog.Content = root;

        void Refresh() => preview.Content = new OutlinedText
        {
            Text = string.IsNullOrWhiteSpace(slot.Name) ? _lang["Unnamed"] : slot.Name,
            Fill = ParseBrush(textBox.Text) ?? SystemColors.ControlTextBrush,
            Stroke = ParseBrush(outlineBox.Text),
            StrokeThickness = width.Value,
            MaxLines = 1
        };
        textBox.TextChanged += (_, _) => Refresh();
        outlineBox.TextChanged += (_, _) => Refresh();
        width.ValueChanged += (_, _) => Refresh();
        Refresh();

        if (dialog.ShowDialog() != true) return;

        var targets = applyAll.IsChecked == true
            ? _config.Slots.Where(s => !string.IsNullOrEmpty(s.FilePath)).ToList()
            : new List<SoundSlotConfig> { slot };
        foreach (var target in targets)
        {
            // Invalid or empty input falls back to the default look.
            target.TextColor = ParseBrush(textBox.Text) == null ? null : textBox.Text.Trim();
            target.OutlineColor = ParseBrush(outlineBox.Text) == null ? null : outlineBox.Text.Trim();
            target.OutlineThickness = width.Value;
            UpdatePadVisual(target.Index);
        }
        SaveConfig();
    }
}
