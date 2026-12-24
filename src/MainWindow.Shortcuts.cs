using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SoundboardVB;

public sealed partial class MainWindow
{
    /// <summary>
    /// NativeAOT-safe shortcut updater using direct COM IShellLinkW / IPersistFile (no dynamic / WScript.Shell).
    /// </summary>
    private void SyncShortcuts(bool create)
    {
        try
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("No process path");
            string iconLocation = string.IsNullOrWhiteSpace(_config.CustomIconPath)
                ? exe
                : WriteShortcutIcon(ResolvePath(_config.CustomIconPath));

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

            int updated = 0;
            foreach (string path in links)
            {
                bool existed = File.Exists(path);
                if (existed)
                {
                    string? target = ReadShortcutTarget(path);
                    if (!string.Equals(target, exe, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                WriteShortcut(path, exe, AppContext.BaseDirectory, iconLocation, 0);
                updated++;
            }

            if (create)
            {
                foreach (string? oldName in new[] { "SoundboardVB", _config.ShortcutName })
                {
                    if (string.IsNullOrEmpty(oldName) || string.Equals(oldName, shortcutName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    foreach (string folder in ownFolders)
                    {
                        string old = Path.Combine(folder, oldName + ".lnk");
                        if (File.Exists(old) && string.Equals(ReadShortcutTarget(old), exe, StringComparison.OrdinalIgnoreCase))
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

    private string ShortcutFileName()
    {
        var invalid = Path.GetInvalidFileNameChars();
        string name = new string((_config.CustomTitle ?? string.Empty)
            .Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return name.Length == 0 ? "SoundboardVB" : name;
    }

    /// <summary>Converts any supported image to a multi-size .ico using WinRT BitmapDecoder/BitmapEncoder (zero WPF).</summary>
    private static string WriteShortcutIcon(string source)
    {
        byte[] sourceBytes = File.ReadAllBytes(source);
        int[] sizes = { 16, 32, 48, 256 };
        var pngs = new List<byte[]>(sizes.Length);

        using (var inStream = new InMemoryRandomAccessStream())
        {
            using (var writer = new DataWriter(inStream))
            {
                writer.WriteBytes(sourceBytes);
                writer.StoreAsync().AsTask().GetAwaiter().GetResult();
                writer.FlushAsync().AsTask().GetAwaiter().GetResult();
                writer.DetachStream();
            }
            inStream.Seek(0);

            var decoder = BitmapDecoder.CreateAsync(inStream).AsTask().GetAwaiter().GetResult();
            uint srcW = decoder.PixelWidth;
            uint srcH = decoder.PixelHeight;

            foreach (int size in sizes)
            {
                double scale = Math.Min((double)size / srcW, (double)size / srcH);
                uint w = Math.Max(1, (uint)Math.Round(srcW * scale));
                uint h = Math.Max(1, (uint)Math.Round(srcH * scale));

                var transform = new BitmapTransform
                {
                    ScaledWidth = w,
                    ScaledHeight = h,
                    InterpolationMode = BitmapInterpolationMode.Fant
                };

                var pixelData = decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Straight,
                    transform,
                    ExifOrientationMode.RespectExifOrientation,
                    ColorManagementMode.DoNotColorManage).AsTask().GetAwaiter().GetResult();

                byte[] srcPixels = pixelData.DetachPixelData();
                byte[] canvas = new byte[size * size * 4];
                int offsetX = (int)((size - w) / 2);
                int offsetY = (int)((size - h) / 2);
                for (int y = 0; y < h; y++)
                {
                    int srcRow = y * (int)w * 4;
                    int dstRow = ((offsetY + y) * size + offsetX) * 4;
                    System.Buffer.BlockCopy(srcPixels, srcRow, canvas, dstRow, (int)w * 4);
                }

                using var outStream = new InMemoryRandomAccessStream();
                var encoder = BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outStream).AsTask().GetAwaiter().GetResult();
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)size, (uint)size, 96, 96, canvas);
                encoder.FlushAsync().AsTask().GetAwaiter().GetResult();

                using var mem = new MemoryStream();
                outStream.Seek(0);
                outStream.AsStreamForRead().CopyTo(mem);
                pngs.Add(mem.ToArray());
            }
        }

        using var ico = new MemoryStream();
        using var bw = new BinaryWriter(ico);
        bw.Write((ushort)0);
        bw.Write((ushort)1);
        bw.Write((ushort)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            bw.Write((byte)(sizes[i] % 256));
            bw.Write((byte)(sizes[i] % 256));
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)32);
            bw.Write(pngs[i].Length);
            bw.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var png in pngs) bw.Write(png);
        bw.Flush();

        byte[] bytes = ico.ToArray();
        string name = "shortcut-" + Convert.ToHexString(SHA256.HashData(bytes))[..10] + ".ico";
        string output = Path.Combine(AppContext.BaseDirectory, name);
        File.WriteAllBytes(output, bytes);
        return output;
    }

    private static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellLinkW = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid IID_IPersistFile = new("0000010b-0000-0000-C000-000000000046");
    private const uint CLSCTX_INPROC_SERVER = 1;

    private static unsafe string? ReadShortcutTarget(string lnkPath)
    {
        Guid clsid = CLSID_ShellLink;
        Guid iidLink = IID_IShellLinkW;
        Guid iidFile = IID_IPersistFile;

        if (CoCreateInstance(&clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, &iidLink, out IntPtr pLink) < 0 || pLink == IntPtr.Zero)
            return null;

        IntPtr pFile = IntPtr.Zero;
        try
        {
            var vLink = *(void***)pLink;
            var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vLink[0];
            if (qi(pLink, &iidFile, &pFile) < 0 || pFile == IntPtr.Zero)
                return null;

            var vFile = *(void***)pFile;
            var load = (delegate* unmanaged[Stdcall]<IntPtr, char*, uint, int>)vFile[5];
            fixed (char* pathPtr = lnkPath)
            {
                if (load(pFile, pathPtr, 0) < 0) return null;
            }

            char* buf = stackalloc char[1024];
            buf[0] = '\0';
            var getPath = (delegate* unmanaged[Stdcall]<IntPtr, char*, int, IntPtr, uint, int>)vLink[3];
            if (getPath(pLink, buf, 1024, IntPtr.Zero, 0) < 0) return null;
            string result = new string(buf);
            return result.Length > 0 ? result : null;
        }
        finally
        {
            if (pFile != IntPtr.Zero) ReleaseCom(pFile);
            ReleaseCom(pLink);
        }
    }

    private static unsafe void WriteShortcut(string lnkPath, string targetPath, string workingDir, string iconPath, int iconIndex)
    {
        Guid clsid = CLSID_ShellLink;
        Guid iidLink = IID_IShellLinkW;
        Guid iidFile = IID_IPersistFile;

        int hr = CoCreateInstance(&clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, &iidLink, out IntPtr pLink);
        if (hr < 0 || pLink == IntPtr.Zero)
            Marshal.ThrowExceptionForHR(hr);

        IntPtr pFile = IntPtr.Zero;
        try
        {
            var vLink = *(void***)pLink;
            var setPath = (delegate* unmanaged[Stdcall]<IntPtr, char*, int>)vLink[20];
            var setWorkDir = (delegate* unmanaged[Stdcall]<IntPtr, char*, int>)vLink[9];
            var setIcon = (delegate* unmanaged[Stdcall]<IntPtr, char*, int, int>)vLink[17];

            fixed (char* tPtr = targetPath)
                Marshal.ThrowExceptionForHR(setPath(pLink, tPtr));
            fixed (char* wPtr = workingDir)
                Marshal.ThrowExceptionForHR(setWorkDir(pLink, wPtr));
            fixed (char* iPtr = iconPath)
                Marshal.ThrowExceptionForHR(setIcon(pLink, iPtr, iconIndex));

            var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vLink[0];
            Marshal.ThrowExceptionForHR(qi(pLink, &iidFile, &pFile));

            var vFile = *(void***)pFile;
            var save = (delegate* unmanaged[Stdcall]<IntPtr, char*, int, int>)vFile[6];
            fixed (char* lPtr = lnkPath)
                Marshal.ThrowExceptionForHR(save(pFile, lPtr, 1));
        }
        finally
        {
            if (pFile != IntPtr.Zero) ReleaseCom(pFile);
            ReleaseCom(pLink);
        }
    }

    private static unsafe void ReleaseCom(IntPtr pUnk)
    {
        var vtbl = *(void***)pUnk;
        var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2];
        release(pUnk);
    }

    [DllImport("ole32.dll")]
    private static extern unsafe int CoCreateInstance(Guid* rclsid, IntPtr pUnkOuter, uint dwClsContext, Guid* riid, out IntPtr ppv);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}
