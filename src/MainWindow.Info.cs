using System.Diagnostics;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace SoundboardVB;

public sealed partial class MainWindow
{
    private const string RepositoryUrl = "https://github.com/tghsdnc/SoundboardVB";

    // ---------------------------------------------------------------- Relative paths

    private static string ResolvePath(string stored) =>
        string.IsNullOrWhiteSpace(stored) ? stored : Path.GetFullPath(stored, AppContext.BaseDirectory);

    private string ToStoredPath(string path) =>
        _config.UseRelativePaths
            ? Path.GetRelativePath(AppContext.BaseDirectory, ResolvePath(path))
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
        string title = string.IsNullOrWhiteSpace(_config.CustomTitle) ? _lang["WindowTitle"] : _config.CustomTitle;
        Title = title;
        _appWindow.Title = title;

        if (!string.IsNullOrWhiteSpace(_config.CustomIconPath))
        {
            string resolved = ResolvePath(_config.CustomIconPath);
            if (File.Exists(resolved))
            {
                try
                {
                    if (Path.GetExtension(resolved).Equals(".ico", StringComparison.OrdinalIgnoreCase))
                        _appWindow.SetIcon(resolved);
                    else
                        _appWindow.SetIcon(WriteShortcutIcon(resolved));
                    return;
                }
                catch (Exception ex)
                {
                    StatusText.Text = _lang.Format("IconLoadFailed", ex.Message);
                }
            }
        }

        string defaultIco = Path.Combine(AppContext.BaseDirectory, "app.ico");
        if (File.Exists(defaultIco))
        {
            try { _appWindow.SetIcon(defaultIco); } catch { }
        }
    }

    private BitmapImage LoadPreviewImage()
    {
        string? candidate = !string.IsNullOrWhiteSpace(_config.CustomIconPath)
            ? ResolvePath(_config.CustomIconPath)
            : Path.Combine(AppContext.BaseDirectory, "app.ico");
        if (!File.Exists(candidate))
            candidate = Path.Combine(AppContext.BaseDirectory, "app.ico");
        return new BitmapImage(new Uri(candidate));
    }

    // ---------------------------------------------------------------- Settings dialog

    private async void InfoBtn_Click(object sender, RoutedEventArgs e)
    {
        var root = new StackPanel { Spacing = 8, MinWidth = 320 };

        root.Children.Add(new TextBlock { Text = _lang["CustomName"] });
        var nameBox = new TextBox { Text = _config.CustomTitle ?? string.Empty, MaxLength = 60 };
        root.Children.Add(nameBox);

        root.Children.Add(new TextBlock { Text = _lang["CustomIcon"] });
        var iconRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var preview = new Image { Width = 32, Height = 32, Source = LoadPreviewImage() };
        var choose = new Button { Content = _lang["ChooseIcon"] };
        var reset = new Button { Content = _lang["ResetDefault"] };

        choose.Click += async (_, _) =>
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, _hwnd);
            foreach (var ext in new[] { ".ico", ".png", ".jpg", ".jpeg", ".bmp" })
                picker.FileTypeFilter.Add(ext);

            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            try
            {
                _config.CustomIconPath = ToStoredPath(file.Path);
                ApplyBranding();
                preview.Source = LoadPreviewImage();
                SaveConfig();
                SyncShortcuts(create: false);
            }
            catch (Exception ex)
            {
                StatusText.Text = _lang.Format("IconLoadFailed", ex.Message);
            }
        };

        reset.Click += (_, _) =>
        {
            _config.CustomIconPath = null;
            ApplyBranding();
            preview.Source = LoadPreviewImage();
            SaveConfig();
            SyncShortcuts(create: false);
        };

        iconRow.Children.Add(preview);
        iconRow.Children.Add(choose);
        iconRow.Children.Add(reset);
        root.Children.Add(iconRow);

        var shortcut = new Button { Content = _lang["CreateShortcut"] };
        shortcut.Click += (_, _) =>
        {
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
            FontSize = 12
        });

        root.Children.Add(new TextBlock
        {
            Text = $"{_lang["Version"]} {typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.2.0"}"
        });

        var link = new HyperlinkButton
        {
            Content = RepositoryUrl,
            NavigateUri = new Uri(RepositoryUrl),
            Padding = new Thickness(0)
        };
        root.Children.Add(link);

        var relative = new CheckBox { Content = _lang["RelativePath"], IsChecked = _config.UseRelativePaths };
        relative.Click += (_, _) => SetRelativePaths(relative.IsChecked == true);
        root.Children.Add(relative);
        root.Children.Add(new TextBlock
        {
            Text = _lang["RelativeTip"],
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            FontSize = 12
        });

        var dialog = new ContentDialog
        {
            Title = _lang["Info"],
            Content = root,
            CloseButtonText = _lang["Close"],
            XamlRoot = RootGrid.XamlRoot
        };

        await dialog.ShowAsync();

        string name = nameBox.Text.Trim();
        _config.CustomTitle = name.Length == 0 ? null : name;
        ApplyBranding();
        SaveConfig();
    }
}
