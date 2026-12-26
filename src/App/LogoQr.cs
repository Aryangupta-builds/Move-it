using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using QRCoder;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MoveIt;

// A QR code PNG with the Move It logo in the middle. Highest error correction, so the covered part can still be read.
// Speed: the logo file is read once, each scaled logo is kept per size, and the last few finished PNGs are kept,
// so showing the same link or pairing code again costs nothing. The returned arrays are shared: callers only read them.
static class LogoQr
{
    const int MaxPngs = 8, MaxLogos = 8;
    const uint Black = 0xFF000000, White = 0xFFFFFFFF;   // BGRA with alpha 255

    static readonly object gate = new();
    static readonly Dictionary<(string, int), byte[]> pngs = new();
    static readonly LinkedList<(string, int)> pngOrder = new();   // first = least recently used
    static readonly Dictionary<int, byte[]> logos = new();   // scaled BGRA logo per box size
    static readonly SemaphoreSlim logoLock = new(1, 1);   // one decode at a time; also guards logoFile
    static byte[]? logoFile;   // Assets/logo.png, read once (no file handle stays open)

    // Use this from the UI: the code is made on the thread pool and the caller never blocks.
    public static async Task<byte[]> PngAsync(string text, int scale, CancellationToken ct = default)
    {
        var key = (text, scale);
        lock (gate)
            if (pngs.TryGetValue(key, out var cached)) { pngOrder.Remove(key); pngOrder.AddLast(key); return cached; }
        var (png, withLogo) = await Task.Run(() => Render(text, scale, ct), ct);
        if (withLogo) Remember(key, png);   // a plain fallback code is not kept: the logo may work next time
        return png;
    }

    // For callers that are NOT on the UI thread only (it waits for the result).
    public static byte[] Png(string text, int scale) => Task.Run(() => PngAsync(text, scale)).GetAwaiter().GetResult();

    static async Task<(byte[] png, bool withLogo)> Render(string text, int scale, CancellationToken ct)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.H);
        try { return (await WithLogo(data, scale, ct), true); }
        catch (OperationCanceledException) { throw; }
        catch { return (new PngByteQRCode(data).GetGraphic(scale), false); }   // no logo is better than no code
    }

    static void Remember((string, int) key, byte[] png)
    {
        lock (gate)
        {
            if (pngs.ContainsKey(key)) pngOrder.Remove(key);
            pngs[key] = png; pngOrder.AddLast(key);
            while (pngOrder.Count > MaxPngs) { pngs.Remove(pngOrder.First!.Value); pngOrder.RemoveFirst(); }
        }
    }

    static async Task<byte[]> WithLogo(QRCodeData data, int scale, CancellationToken ct)
    {
        var m = data.ModuleMatrix;
        int side = m.Count * scale;
        int box = (int)(side * 0.17), pad = (int)(box * 0.62), mid = side / 2;
        var px = Paint(m, scale, side, mid, pad);
        var logo = await ScaledLogo(box, ct);
        Blend(px, side, logo, box, mid);
        ct.ThrowIfCancellationRequested();

        using var mem = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, mem);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)side, (uint)side, 96, 96, px);
        await encoder.FlushAsync();
        mem.Seek(0);
        var result = new MemoryStream((int)mem.Size);
        await mem.AsStreamForRead().CopyToAsync(result, ct);
        return result.ToArray();
    }

    // One pixel row is filled per module row, then copied for the other rows of that module (no per-pixel byte writes). Not async: it uses Span.
    static byte[] Paint(List<System.Collections.BitArray> m, int scale, int side, int mid, int pad)
    {
        var px = new byte[side * side * 4];
        var pix = MemoryMarshal.Cast<byte, uint>(px);
        for (int my = 0; my < m.Count; my++)
        {
            var row = m[my];
            var first = pix.Slice(my * scale * side, side);
            for (int mx = 0; mx < row.Count; mx++) first.Slice(mx * scale, scale).Fill(row[mx] ? Black : White);
            for (int r = 1; r < scale; r++) first.CopyTo(pix.Slice((my * scale + r) * side, side));
        }
        for (int y = mid - pad; y < mid + pad; y++) pix.Slice(y * side + mid - pad, 2 * pad).Fill(White);   // white square under the logo
        return px;
    }

    static void Blend(byte[] px, int side, byte[] logo, int box, int mid)
    {
        for (int y = 0; y < box; y++)
            for (int x = 0; x < box; x++)
            {
                int from = (y * box + x) * 4, to = ((mid - box / 2 + y) * side + mid - box / 2 + x) * 4, a = logo[from + 3];
                for (int k = 0; k < 3; k++) px[to + k] = (byte)((logo[from + k] * a + px[to + k] * (255 - a)) / 255);
            }
    }

    // The logo decoded and scaled once per box size (the QR size decides the box); later codes of the same size reuse it.
    static async Task<byte[]> ScaledLogo(int box, CancellationToken ct)
    {
        lock (gate) if (logos.TryGetValue(box, out var early)) return early;
        await logoLock.WaitAsync(ct);
        try
        {
            lock (gate) if (logos.TryGetValue(box, out var late)) return late;
            logoFile ??= await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png"), ct);
            using var mem = new InMemoryRandomAccessStream();
            await mem.WriteAsync(logoFile.AsBuffer()); mem.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(mem);
            var size = new BitmapTransform { ScaledWidth = (uint)box, ScaledHeight = (uint)box, InterpolationMode = BitmapInterpolationMode.Fant };
            var px = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, size,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
            lock (gate) { if (logos.Count >= MaxLogos) logos.Clear(); logos[box] = px; }
            return px;
        }
        finally { logoLock.Release(); }
    }
}
