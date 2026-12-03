using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MoveIt;

// Reads the real icon of an .exe / .dll / .ico / Start Menu shortcut and returns it as a PNG (up to 128 px).
// Why this file exists: the WinRT thumbnail API often answers "this is only a generic file-type icon" for programs,
// so the Auto updater list fell back to a letter tile for almost every app. The classic Windows icon functions
// (PrivateExtractIcons / the shell image list) return the icon that is really stored in the program.
// No new library: only Windows' own DLLs. Everything is wrapped in try/catch, a failure just returns null.
static class NativeIcon
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, IntPtr[] icons, uint[] ids, uint count, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr h, out ICONINFO info);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, out BITMAP bm);
    [DllImport("gdi32.dll")] static extern int GetDIBits(IntPtr dc, IntPtr bmp, uint start, uint lines, byte[]? bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfoW(string path, uint attrs, ref SHFILEINFO fi, uint size, uint flags);
    [DllImport("shell32.dll")] static extern int SHGetImageList(int list, ref Guid iid, out IntPtr ppv);
    [DllImport("comctl32.dll")] static extern IntPtr ImageList_GetIcon(IntPtr himl, int index, uint flags);

    [StructLayout(LayoutKind.Sequential)] struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
    [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER { public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount; public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO { public IntPtr hIcon; public int iIcon; public uint dwAttributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName; }

    const uint SHGFI_SYSICONINDEX = 0x4000;
    static Guid IID_IImageList = new("46EB5926-582E-4017-9FDF-E8998DAA0950");

    /// <summary>The icon of this file as PNG bytes (max 128 px), or null when it has none. index = icon number inside an .exe/.dll (0 = first).</summary>
    public static async Task<byte[]?> PngAsync(string path, int index = 0)
    {
        try
        {
            var raw = await Task.Run(() => Extract(path, index));
            if (raw == null) return null;
            var (bgra, w, h) = raw.Value;
            using var ms = new InMemoryRandomAccessStream();
            var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ms);
            enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)w, (uint)h, 96, 96, bgra);
            await enc.FlushAsync();
            var bytes = new byte[ms.Size];
            ms.Seek(0);
            await ms.ReadAsync(bytes.AsBuffer(), (uint)ms.Size, InputStreamOptions.None);
            return bytes.Length > 100 ? bytes : null;
        }
        catch { return null; }
    }

    static (byte[] Bgra, int W, int H)? Extract(string path, int index)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        IntPtr icon = IntPtr.Zero;
        try
        {
            if (ext is ".exe" or ".dll" or ".ico" or ".icl" or ".cpl" or ".scr")
            {
                var icons = new IntPtr[1]; var ids = new uint[1];
                // the system picks the stored image that fits 128 px best; 0 = nothing found
                uint n = PrivateExtractIconsW(path, index, 128, 128, icons, ids, 1, 0);
                if (n > 0 && icons[0] != IntPtr.Zero) icon = icons[0];
                // an .exe without any icon would only give Windows' generic program icon: that is not a logo, so say "none"
                if (icon == IntPtr.Zero && ext != ".ico") return null;
            }
            if (icon == IntPtr.Zero)
            {
                // shortcuts and other files: the shell's 48 px icon (for a .lnk this is the icon of the program it points to)
                var fi = new SHFILEINFO();
                if (SHGetFileInfoW(path, 0, ref fi, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_SYSICONINDEX) == IntPtr.Zero) return null;
                if (SHGetImageList(2, ref IID_IImageList, out var list) != 0 || list == IntPtr.Zero) return null;   // 2 = extra large (48 px)
                try { icon = ImageList_GetIcon(list, fi.iIcon, 0); }
                finally { Marshal.Release(list); }
            }
            return icon == IntPtr.Zero ? null : IconToBgra(icon);
        }
        catch { return null; }
        finally { if (icon != IntPtr.Zero) DestroyIcon(icon); }
    }

    static (byte[], int, int)? IconToBgra(IntPtr hIcon)
    {
        if (!GetIconInfo(hIcon, out var ii)) return null;
        try
        {
            if (ii.hbmColor == IntPtr.Zero) return null;   // black-and-white cursor-style icon: not a logo
            if (GetObject(ii.hbmColor, Marshal.SizeOf<BITMAP>(), out var bm) == 0) return null;
            int w = bm.bmWidth, h = bm.bmHeight;
            if (w < 8 || h < 8 || w > 1024 || h > 1024) return null;
            var px = ReadBits(ii.hbmColor, w, h); if (px == null) return null;
            bool hasAlpha = false;
            for (int i = 3; i < px.Length; i += 4) if (px[i] != 0) { hasAlpha = true; break; }
            if (!hasAlpha)
            {
                // old-style icon: transparency is in the separate mask (black = visible, white = see-through)
                var mask = ii.hbmMask != IntPtr.Zero ? ReadBits(ii.hbmMask, w, h) : null;
                for (int i = 0; i < w * h; i++) px[i * 4 + 3] = mask == null || mask[i * 4] == 0 ? (byte)255 : (byte)0;
            }
            return (px, w, h);
        }
        finally
        {
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
        }
    }

    // pixels of a bitmap as top-down BGRA (4 bytes each)
    static byte[]? ReadBits(IntPtr bmp, int w, int h)
    {
        var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var buf = new byte[w * h * 4];
        var dc = GetDC(IntPtr.Zero);
        try { return GetDIBits(dc, bmp, 0, (uint)h, buf, ref bi, 0) == 0 ? null : buf; }
        finally { ReleaseDC(IntPtr.Zero, dc); }
    }
}
