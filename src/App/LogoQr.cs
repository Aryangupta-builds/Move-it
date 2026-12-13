using System.IO;
using QRCoder;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MoveIt;

// A QR code PNG with the Move It logo in the middle. Highest error correction, so the covered part can still be read.
static class LogoQr
{
    public static byte[] Png(string text, int scale)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.H);
        try { return Task.Run(() => WithLogo(data, scale)).GetAwaiter().GetResult(); }   // thread pool: no UI deadlock
        catch { return new PngByteQRCode(data).GetGraphic(scale); }   // no logo is better than no code
    }

    static async Task<byte[]> WithLogo(QRCodeData data, int scale)
    {
        var m = data.ModuleMatrix;
        int side = m.Count * scale;
        var px = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int i = (y * side + x) * 4;
                px[i] = px[i + 1] = px[i + 2] = m[y / scale][x / scale] ? (byte)0 : (byte)255;
                px[i + 3] = 255;
            }

        int box = (int)(side * 0.17), pad = (int)(box * 0.62), mid = side / 2;
        for (int y = mid - pad; y < mid + pad; y++)
            for (int x = mid - pad; x < mid + pad; x++)
                Array.Fill(px, (byte)255, (y * side + x) * 4, 4);

        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png"));
        var decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream());
        var size = new BitmapTransform { ScaledWidth = (uint)box, ScaledHeight = (uint)box, InterpolationMode = BitmapInterpolationMode.Fant };
        var logo = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, size,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
        for (int y = 0; y < box; y++)
            for (int x = 0; x < box; x++)
            {
                int from = (y * box + x) * 4, to = ((mid - box / 2 + y) * side + mid - box / 2 + x) * 4, a = logo[from + 3];
                for (int k = 0; k < 3; k++) px[to + k] = (byte)((logo[from + k] * a + px[to + k] * (255 - a)) / 255);
            }

        using var mem = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, mem);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)side, (uint)side, 96, 96, px);
        await encoder.FlushAsync();
        mem.Seek(0);
        var result = new MemoryStream();
        await mem.AsStreamForRead().CopyToAsync(result);
        return result.ToArray();
    }
}
