using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SoundboardVB;

public partial class MainWindow
{
    /// <summary>
    /// Points every shortcut to this exe at the current icon. With <paramref name="create"/>,
    /// also creates one on the desktop and one next to the exe.
    /// </summary>
    private void SyncShortcuts(bool create)
    {
        try
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("No process path");
            string iconLocation = string.IsNullOrWhiteSpace(_config.CustomIconPath)
                ? exe + ",0"
                : WriteShortcutIcon(ResolvePath(_config.CustomIconPath)) + ",0";

            var folders = new (string Path, SearchOption Depth)[]
            {
                (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), SearchOption.TopDirectoryOnly),
                (Environment.GetFolderPath(Environment.SpecialFolder.Programs), SearchOption.AllDirectories),
                (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"), SearchOption.TopDirectoryOnly),
                (AppContext.BaseDirectory, SearchOption.TopDirectoryOnly)
            };

            var links = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (folder, depth) in folders)
            {
                if (Directory.Exists(folder))
                    links.UnionWith(Directory.GetFiles(folder, "*.lnk", depth));
            }

            string shortcutName = ShortcutFileName();
            var ownFolders = new[] { folders[0].Path, AppContext.BaseDirectory };
            if (create)
            {
                foreach (string folder in ownFolders)
                    links.Add(Path.Combine(folder, shortcutName + ".lnk"));
            }

            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            int updated = 0;
            foreach (string path in links)
            {
                bool existed = File.Exists(path);
                dynamic link = shell.CreateShortcut(path);
                // Never touch a shortcut that belongs to another program.
                if (existed && !string.Equals((string)link.TargetPath, exe, StringComparison.OrdinalIgnoreCase))
                    continue;

                link.TargetPath = exe;
                link.WorkingDirectory = AppContext.BaseDirectory;
                link.IconLocation = iconLocation;
                link.Save();
                updated++;
            }

            if (create)
            {
                // Replace the shortcuts we created earlier under another name, so renaming leaves no duplicates.
                foreach (string oldName in new[] { "SoundboardVB", _config.ShortcutName })
                {
                    if (string.IsNullOrEmpty(oldName) || string.Equals(oldName, shortcutName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    foreach (string folder in ownFolders)
                    {
                        string old = Path.Combine(folder, oldName + ".lnk");
                        if (File.Exists(old)
                            && string.Equals((string)shell.CreateShortcut(old).TargetPath, exe, StringComparison.OrdinalIgnoreCase))
                        {
                            File.Delete(old);
                        }
                    }
                }
                _config.ShortcutName = shortcutName;
                SaveConfig();
            }

            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
            StatusText.Text = _lang.Format("ShortcutDone", updated);
        }
        catch (Exception ex)
        {
            StatusText.Text = _lang.Format("ShortcutFailed", ex.Message);
        }
    }

    /// <summary>The custom app name as a legal file name; the original name when none is set.</summary>
    private string ShortcutFileName()
    {
        var invalid = Path.GetInvalidFileNameChars();
        string name = new string((_config.CustomTitle ?? string.Empty)
            .Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return name.Length == 0 ? "SoundboardVB" : name;
    }

    /// <summary>Converts any supported image to a multi-size .ico, which is what shortcuts require.</summary>
    private static string WriteShortcutIcon(string source)
    {
        BitmapSource image;
        using (var input = File.OpenRead(source))
        {
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            image = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
        }

        int[] sizes = { 16, 32, 48, 256 };
        var pngs = new List<byte[]>();
        foreach (int size in sizes)
        {
            double scale = Math.Min((double)size / image.PixelWidth, (double)size / image.PixelHeight);
            double w = image.PixelWidth * scale, h = image.PixelHeight * scale;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawImage(image, new Rect((size - w) / 2, (size - h) / 2, w, h));
            var target = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            target.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            using var png = new MemoryStream();
            encoder.Save(png);
            pngs.Add(png.ToArray());
        }

        using var ico = new MemoryStream();
        using var writer = new BinaryWriter(ico);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            writer.Write((byte)(sizes[i] % 256));
            writer.Write((byte)(sizes[i] % 256));
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(pngs[i].Length);
            writer.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var png in pngs) writer.Write(png);
        writer.Flush();

        byte[] bytes = ico.ToArray();
        // Content-based name, so Explorer's icon cache cannot show a stale picture.
        string name = "shortcut-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..10] + ".ico";
        string output = Path.Combine(AppContext.BaseDirectory, name);
        File.WriteAllBytes(output, bytes);
        return output;
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}