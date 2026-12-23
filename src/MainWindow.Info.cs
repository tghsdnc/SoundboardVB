using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Imaging;

namespace SoundboardVB;

public partial class MainWindow
{
    private const string RepositoryUrl = "https://github.com/tghsdnc/SoundboardVB";

    // ---------------------------------------------------------------- Relative paths

    /// <summary>Stored path (absolute or relative to the app folder) to a full path.</summary>
    private static string ResolvePath(string stored) =>
        string.IsNullOrWhiteSpace(stored) ? stored : Path.GetFullPath(stored, AppContext.BaseDirectory);

    private string ToStoredPath(string path) =>
        _config.UseRelativePaths
            ? Path.GetRelativePath(AppContext.BaseDirectory, ResolvePath(path)) // stays absolute across drives
            : ResolvePath(path);

    private void SetRelativePaths(bool relative)
    {
        _config.UseRelativePaths = relative;
        foreach (var slot in _config.Slots)
        {
            if (string.IsNullOrWhiteSpace(slot.FilePath)) continue;
            slot.FilePath = ToStoredPath(slot.FilePath);
            UpdatePadVisual(slot.Index);
        }
        if (!string.IsNullOrWhiteSpace(_config.CustomIconPath))
            _config.CustomIconPath = ToStoredPath(_config.CustomIconPath);
        SaveConfig();
        StatusText.Text = _lang[relative ? "RelativeOn" : "RelativeOff"];
    }

    // ---------------------------------------------------------------- Custom name and icon

    private void ApplyBranding()
    {
        Title = string.IsNullOrWhiteSpace(_config.CustomTitle) ? _lang["WindowTitle"] : _config.CustomTitle;

        if (!string.IsNullOrWhiteSpace(_config.CustomIconPath))
        {
            try
            {
                Icon = LoadIcon(ResolvePath(_config.CustomIconPath));
                return;
            }
            catch (Exception ex)
            {
                // Missing or broken file: keep the setting, show the built-in icon.
                StatusText.Text = _lang.Format("IconLoadFailed", ex.Message);
            }
        }

        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/app.ico"));
    }

    private static BitmapFrame LoadIcon(string path)
    {
        // OnLoad so the file is not kept locked.
        using var stream = File.OpenRead(path);
        return BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    // ---------------------------------------------------------------- Settings

    private void InfoBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Window
        {
            Title = _lang["Info"],
            Width = 360,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Owner = this
        };

        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(new TextBlock { Text = _lang["CustomName"], Margin = new Thickness(0, 0, 0, 3) });
        var nameBox = new TextBox { Text = _config.CustomTitle ?? string.Empty, MaxLength = 60, Margin = new Thickness(0, 0, 0, 10) };
        root.Children.Add(nameBox);

        root.Children.Add(new TextBlock { Text = _lang["CustomIcon"], Margin = new Thickness(0, 0, 0, 3) });
        var iconRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var preview = new Image { Width = 32, Height = 32, Source = Icon, Margin = new Thickness(0, 0, 10, 0) };
        var choose = new Button { Content = _lang["ChooseIcon"], Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 6, 0) };
        var reset = new Button { Content = _lang["ResetDefault"], Padding = new Thickness(10, 2, 10, 2) };
        choose.Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Icon / Image|*.ico;*.png;*.jpg;*.jpeg;*.bmp" };
            if (picker.ShowDialog(dialog) != true) return;
            try
            {
                LoadIcon(picker.FileName); // validate before saving
            }
            catch (Exception ex)
            {
                StatusText.Text = _lang.Format("IconLoadFailed", ex.Message);
                return;
            }
            _config.CustomIconPath = ToStoredPath(picker.FileName);
            ApplyBranding();
            preview.Source = Icon;
            SaveConfig();
            SyncShortcuts(create: false);
        };
        reset.Click += (_, _) =>
        {
            _config.CustomIconPath = null;
            ApplyBranding();
            preview.Source = Icon;
            SaveConfig();
            SyncShortcuts(create: false);
        };
        iconRow.Children.Add(preview);
        iconRow.Children.Add(choose);
        iconRow.Children.Add(reset);
        root.Children.Add(iconRow);

        var shortcut = new Button
        {
            Content = _lang["CreateShortcut"],
            Padding = new Thickness(10, 2, 10, 2),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        shortcut.Click += (_, _) =>
        {
            // Use what is typed right now, not only what was saved when the window last closed.
            string typed = nameBox.Text.Trim();
            _config.CustomTitle = typed.Length == 0 ? null : typed;
            ApplyBranding();
            SaveConfig();
            SyncShortcuts(create: true);
        };
        root.Children.Add(shortcut);
        root.Children.Add(new TextBlock
        {
            Text = _lang["ShortcutNote"],
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            Margin = new Thickness(0, 4, 0, 12)
        });
        root.Children.Add(new TextBlock
        {
            Text = $"{_lang["Version"]} {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}",
            Margin = new Thickness(0, 2, 0, 8)
        });

        var link = new Hyperlink(new Run(RepositoryUrl));
        link.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(RepositoryUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                StatusText.Text = ex.Message;
            }
        };
        var linkText = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        linkText.Inlines.Add(link);
        root.Children.Add(linkText);

        var relative = new CheckBox { Content = _lang["RelativePath"], IsChecked = _config.UseRelativePaths };
        relative.Click += (_, _) => SetRelativePaths(relative.IsChecked == true);
        root.Children.Add(relative);
        root.Children.Add(new TextBlock
        {
            Text = _lang["RelativeTip"],
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            Margin = new Thickness(0, 4, 0, 12)
        });

        root.Children.Add(new Button
        {
            Content = _lang["Close"],
            Width = 70,
            IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right
        });

        dialog.Content = root;
        dialog.ShowDialog();

        // The name is committed when the dialog closes.
        string name = nameBox.Text.Trim();
        _config.CustomTitle = name.Length == 0 ? null : name;
        ApplyBranding();
        SaveConfig();
    }
}
