using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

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
        SaveConfig();
        StatusText.Text = _lang[relative ? "RelativeOn" : "RelativeOff"];
    }

    // ---------------------------------------------------------------- About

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
        root.Children.Add(new TextBlock { Text = _lang["WindowTitle"], FontSize = 16, FontWeight = FontWeights.Bold });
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
    }
}
