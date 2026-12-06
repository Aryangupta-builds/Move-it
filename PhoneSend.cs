using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace MoveIt;

public sealed record PhoneFound(string Name, string Ip, int Port);
public sealed record PhoneProgress(long Done, long Total, string File, int Index, int Count);
public sealed record PhoneItem(string Path, string Folder);   // Folder = sub folder inside Downloads/MOVE IT on the phone, "" = none

// MIP4: same as P2pCrypto.kt. Keys = SHA-256(label + secret + senderPub + receiverPub); code = first 4 bytes (big-endian, unsigned) % 9000 + 1000.
static class Mip4
{
    public const int Record = 16384;

    public static (byte[] send, byte[] recv, string code) Derive(ECDiffieHellman mine, byte[] theirPub, bool iAmSender)
    {
        using var other = ECDiffieHellman.Create();
        other.ImportSubjectPublicKeyInfo(theirPub, out _);
        byte[] secret = mine.DeriveRawSecretAgreement(other.PublicKey);
        byte[] mineEnc = mine.ExportSubjectPublicKeyInfo();
        byte[] senderPub = iAmSender ? mineEnc : theirPub, receiverPub = iAmSender ? theirPub : mineEnc;
        byte[] H(string label)
        {
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            h.AppendData(Encoding.UTF8.GetBytes(label)); h.AppendData(secret); h.AppendData(senderPub); h.AppendData(receiverPub);
            return h.GetHashAndReset();
        }
        byte[] s2r = H("MOVEIT-MIP4 s2r"), r2s = H("MOVEIT-MIP4 r2s"), sas = H("MOVEIT-MIP4 code");
        string code = (BinaryPrimitives.ReadUInt32BigEndian(sas) % 9000 + 1000).ToString();
        return iAmSender ? (s2r, r2s, code) : (r2s, s2r, code);
    }
}

// Mip4Stream: one stream for both directions: writes are cut into encrypted records (the part record waits for FlushAsync), reads check and open the records.
sealed class Mip4Stream : Stream
{
    readonly Stream net; readonly AesGcm snd, rcv;
    readonly byte[] wbuf = new byte[Mip4.Record]; int wn; ulong sc, rc;
    byte[] rbuf = Array.Empty<byte>(); int rpos;

    public Mip4Stream(Stream net, byte[] sendKey, byte[] recvKey) { this.net = net; snd = new AesGcm(sendKey, 16); rcv = new AesGcm(recvKey, 16); }

    byte[] Seal()
    {
        Span<byte> nonce = stackalloc byte[12]; nonce.Clear();
        BinaryPrimitives.WriteUInt64BigEndian(nonce[4..], sc++);
        var rec = new byte[4 + wn + 16];
        BinaryPrimitives.WriteInt32BigEndian(rec, wn + 16);
        snd.Encrypt(nonce, wbuf.AsSpan(0, wn), rec.AsSpan(4, wn), rec.AsSpan(4 + wn, 16));
        wn = 0;
        return rec;
    }

    byte[] Open(byte[] ct)
    {
        Span<byte> nonce = stackalloc byte[12]; nonce.Clear();
        BinaryPrimitives.WriteUInt64BigEndian(nonce[4..], rc++);
        var plain = new byte[ct.Length - 16];
        try { rcv.Decrypt(nonce, ct.AsSpan(0, plain.Length), ct.AsSpan(plain.Length, 16), plain); }
        catch (CryptographicException) { throw new IOException("The data was changed on the way. The transfer was stopped."); }
        return plain;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> src, CancellationToken ct = default)
    {
        while (src.Length > 0)
        {
            if (wn == wbuf.Length) await net.WriteAsync(Seal(), ct);
            int c = Math.Min(src.Length, wbuf.Length - wn);
            src.Slice(0, c).CopyTo(wbuf.AsMemory(wn)); wn += c; src = src.Slice(c);
        }
    }

    public override async Task FlushAsync(CancellationToken ct)
    {
        if (wn > 0) await net.WriteAsync(Seal(), ct);
        await net.FlushAsync(ct);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> dest, CancellationToken ct = default)
    {
        if (dest.Length == 0) return 0;
        while (rpos >= rbuf.Length)
        {
            var head = new byte[4]; await net.ReadExactlyAsync(head.AsMemory(), ct);
            int len = BinaryPrimitives.ReadInt32BigEndian(head);
            if (len < 16 || len > Mip4.Record + 16) throw new IOException("Bad data from the phone.");
            var ct2 = new byte[len]; await net.ReadExactlyAsync(ct2.AsMemory(), ct);
            rbuf = Open(ct2); rpos = 0;
        }
        int n = Math.Min(dest.Length, rbuf.Length - rpos);
        rbuf.AsMemory(rpos, n).CopyTo(dest); rpos += n;
        return n;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) { snd.Dispose(); rcv.Dispose(); } base.Dispose(disposing); }
}

// LAPTOP -> PHONE. The phone shows "Ready to Receive" (home > PC to Phone) and speaks the protocol described in the Android file P2p.kt:
// UDP 50510 discovery, TCP 50508, "MIP4" (ECDH + AES-256-GCM records, see Mip4 below and P2pCrypto.kt), SHA-256 after each file, frames = int32 big-endian length + UTF-8 JSON. The phone always asks Accept / Reject first.
public static class PhoneSender
{
    const int UdpPort = 50510, TcpPort = 50508, Chunk = 1 << 18;
    public const int DefaultPort = TcpPort;

    public const int MaxFiles = 195000;

    // every file of a folder, with the sub folder it should have on the phone
    public static (List<PhoneItem> items, long bytes) ReadFolder(string root)
    {
        var list = new List<PhoneItem>(); long bytes = 0;
        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        var top = new DirectoryInfo(root);
        string name = top.Parent == null ? "Drive" : top.Name;
        foreach (var f in top.EnumerateFiles("*", opt))
        {
            string sub = Path.GetRelativePath(root, f.DirectoryName ?? root);
            string rel = sub == "." ? name : name + "/" + sub.Replace('\\', '/');
            list.Add(new PhoneItem(f.FullName, rel)); bytes += f.Length;
            if (list.Count >= MaxFiles) break;
        }
        return (list, bytes);
    }

    public static async Task FindAsync(Action<PhoneFound> found, CancellationToken stop)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
        cts.CancelAfter(6000);
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
        var targets = Broadcasts();
        var query = Encoding.UTF8.GetBytes("MOVEIT-P2P?");
        var seen = new HashSet<string>();
        var asking = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    foreach (var t in targets) { try { await udp.SendAsync(query, query.Length, new IPEndPoint(t, UdpPort)); } catch (SocketException) { } }
                    await Task.Delay(1000, cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        });
        while (!cts.IsCancellationRequested)
        {
            try
            {
                var r = await udp.ReceiveAsync(cts.Token);
                using var doc = JsonDocument.Parse(r.Buffer);
                var o = doc.RootElement;
                if (!o.TryGetProperty("app", out var app) || app.GetString() != "moveit-p2p") continue;
                string ip = r.RemoteEndPoint.Address.ToString();
                if (!seen.Add(ip)) continue;
                string name = o.TryGetProperty("name", out var n) ? n.GetString() ?? "Android phone" : "Android phone";
                int port = o.TryGetProperty("port", out var p) && p.TryGetInt32(out var v) ? v : TcpPort;
                found(new PhoneFound(name, ip, port));
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { await Task.Delay(100); }
            catch (JsonException) { }
        }
        cts.Cancel();
        await asking;
    }

    public static List<IPAddress> Broadcasts()
    {
        var list = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var a in ni.GetIPProperties().UnicastAddresses)
                {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = a.Address.GetAddressBytes(); var mask = a.IPv4Mask.GetAddressBytes();
                    var b = new byte[4];
                    for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | (~mask[i] & 0xFF));
                    list.Add(new IPAddress(b));
                }
            }
        }
        catch { }
        return list;
    }

    static async Task WriteInt(Stream s, int v, CancellationToken ct)
    {
        var b = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(b, v);
        await s.WriteAsync(b.AsMemory(), ct);
    }

    static async Task WriteFrame(Stream s, object o, CancellationToken ct)
    {
        var b = JsonSerializer.SerializeToUtf8Bytes(o);
        await WriteInt(s, b.Length, ct);
        await s.WriteAsync(b.AsMemory(), ct);
    }

    static async Task<JsonDocument> ReadFrame(Stream s, CancellationToken ct)
    {
        var head = new byte[4]; await s.ReadExactlyAsync(head.AsMemory(), ct);
        int n = BinaryPrimitives.ReadInt32BigEndian(head);
        if (n <= 0 || n > (1 << 20)) throw new IOException("Bad answer from the phone.");
        var b = new byte[n]; await s.ReadExactlyAsync(b.AsMemory(), ct);
        return JsonDocument.Parse(b);
    }

    // Returns the text to show. Throws on a broken connection; OperationCanceledException when cancelled or timed out.
    public static async Task<string> SendAsync(string ip, int port, string myName, string code, IReadOnlyList<PhoneItem> items,
        Action<string> status, IProgress<PhoneProgress> progress, CancellationToken ct)
    {
        var chosen = items.Select(i => (Info: new FileInfo(i.Path), i.Folder)).Where(x => x.Info.Exists).ToList();
        var files = chosen.Select(x => x.Info).ToList();
        if (files.Count == 0) return "The chosen files no longer exist.";
        long total = files.Sum(f => f.Length);
        using var tcp = new TcpClient { NoDelay = true };
        using (var c = CancellationTokenSource.CreateLinkedTokenSource(ct)) { c.CancelAfter(6000); await tcp.ConnectAsync(ip, port, c.Token); }
        var raw = tcp.GetStream();
        await raw.WriteAsync("MIP4"u8.ToArray().AsMemory(), ct);
        using var ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        await WriteFrame(raw, new { pub = Convert.ToBase64String(ecdh.ExportSubjectPublicKeyInfo()) }, ct);
        await raw.FlushAsync(ct);
        byte[] theirPub;
        using (var shake = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            shake.CancelAfter(15000);
            using var theirs = await ReadFrame(raw, shake.Token);
            theirPub = Convert.FromBase64String(theirs.RootElement.GetProperty("pub").GetString() ?? "");
        }
        var (sendKey, recvKey, sas) = Mip4.Derive(ecdh, theirPub, true);
        using var net = new Mip4Stream(raw, sendKey, recvKey);   // from here on everything is encrypted
        var o = net;
        await WriteFrame(o, new { name = myName, from = "pc", kind = "files", count = files.Count, bytes = total, preview = files.Take(8).Select(f => f.Name).ToArray() }, ct);
        await o.FlushAsync(ct);
        status($"Tap Accept on the phone. It should show the code {sas}. If the codes differ, cancel.");
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            wait.CancelAfter(75000);
            using var hello = await ReadFrame(net, wait.Token);
            var h = hello.RootElement;
            if (!h.GetProperty("ok").GetBoolean()) return h.TryGetProperty("why", out var w) ? w.GetString() ?? "The phone rejected the transfer." : "The phone rejected the transfer.";
        }
        status("Sending...");
        var buf = new byte[Chunk];
        long done = 0, lastTick = 0; int index = 0;
        var answer = new byte[1];
        // a phone that stops answering for 10 minutes ends the transfer
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (f, folder) in chosen)
        {
            index++;
            idle.CancelAfter(TimeSpan.FromMinutes(10));
            long size = f.Length;
            await WriteFrame(o, new { cat = "other", name = f.Name, rel = folder, size, mtime = new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds() }, idle.Token);
            await o.FlushAsync(idle.Token);
            await net.ReadExactlyAsync(answer.AsMemory(), idle.Token);
            if (answer[0] != 1) { done += size; continue; }
            FileStream? input = null;
            try { input = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            long left = size;
            if (input != null)
            {
                await using (input)
                {
                    while (left > 0)
                    {
                        int n;
                        try { n = await input.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, left)), idle.Token); }
                        catch (IOException) { n = 0; }
                        if (n <= 0) break;
                        idle.CancelAfter(TimeSpan.FromMinutes(10));
                        await WriteInt(o, n, idle.Token);
                        await o.WriteAsync(buf.AsMemory(0, n), idle.Token);
                        hash.AppendData(buf, 0, n);
                        left -= n; done += n;
                        long now = Environment.TickCount64;
                        if (now - lastTick > 250) { lastTick = now; progress.Report(new PhoneProgress(done, total, f.Name, index, files.Count)); }
                    }
                }
            }
            var digest = hash.GetHashAndReset();   // also clears a file that was abandoned
            if (input != null && left == 0) { await WriteInt(o, 0, idle.Token); await o.WriteAsync(digest.AsMemory(), idle.Token); }
            else { await WriteInt(o, -1, idle.Token); done += left; }
        }
        await WriteInt(o, 0, idle.Token);
        await o.FlushAsync(idle.Token);
        progress.Report(new PhoneProgress(done, total, "", files.Count, files.Count));
        using var sum = await ReadFrame(net, idle.Token);
        var r = sum.RootElement;
        int saved = r.GetProperty("saved").GetInt32(), failed = r.GetProperty("failed").GetInt32();
        return failed == 0 ? $"Transfer completed: {saved} file(s) are on the phone in Downloads/MOVE IT."
            : $"Finished: {saved} file(s) saved, {failed} failed. Check the phone for details.";
    }
}

public sealed partial class MainWindow
{
    async void PhoneSend_Click(object s, RoutedEventArgs e)
    {
        if (dialogOpen) return;
        dialogOpen = true;
        var toSend = new List<PhoneItem>();
        CancellationTokenSource? sending = null;
        var finding = new CancellationTokenSource();
        try
        {
            string code = RandomNumberGenerator.GetInt32(1000, 10000).ToString();
            var chosen = new TextBlock { Text = "No files chosen.", TextWrapping = TextWrapping.Wrap };
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var bar = new ProgressBar { Maximum = 1000, Visibility = Visibility.Collapsed };
            var list = new StackPanel { Spacing = 6 };
            var pick = new Button { Content = "Choose files", Style = Sty("MiButton"), HorizontalAlignment = HorizontalAlignment.Stretch };
            var folderBtn = new Button { Content = "Choose a folder", Style = Sty("MiButton"), HorizontalAlignment = HorizontalAlignment.Stretch };
            var find = new Button { Content = "Find phones", Style = Sty("MiPrimaryButton"), HorizontalAlignment = HorizontalAlignment.Stretch };
            var address = new TextBox { PlaceholderText = "Phone address, e.g. 192.168.1.20" };
            var direct = new Button { Content = "Send to this address", Style = Sty("MiButton"), HorizontalAlignment = HorizontalAlignment.Stretch };
            chosen.Opacity = 0.75; status.Opacity = 0.9;
            TextBlock Head(string n, string t) => new() { Text = n + "  " + t, Style = Sty("MiHeading"), FontSize = 18 };
            TextBlock Hint(string t) => new() { Text = t, Style = Sty("MiCaption"), TextWrapping = TextWrapping.Wrap };

            // ----- chosen files: add by picking OR by drag and drop; every file shows a small preview with a remove button -----
            var preview = new StackPanel { Spacing = 4 };
            var previewScroll = new ScrollViewer { MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = preview };
            var clearBtn = new Button { Content = "Clear all", Style = Sty("MiButton"), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
            void AddItems(IEnumerable<PhoneItem> add)
            {
                var have = new HashSet<string>(toSend.Select(i => i.Folder + "|" + i.Path), StringComparer.OrdinalIgnoreCase);
                foreach (var it in add) { if (toSend.Count >= PhoneSender.MaxFiles) break; if (have.Add(it.Folder + "|" + it.Path)) toSend.Add(it); }
            }
            UIElement PreviewRow(PhoneItem it)
            {
                var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var thumb = new Image { Width = 44, Height = 44, Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
                var tile = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(8), Child = thumb, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 128)) };
                async void LoadThumb()
                {
                    try
                    {
                        var f = await Windows.Storage.StorageFile.GetFileFromPathAsync(it.Path);
                        using var th = await f.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 96);
                        if (th == null) return;
                        var bi = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(); await bi.SetSourceAsync(th); thumb.Source = bi;
                    }
                    catch { }
                }
                LoadThumb();
                row.Children.Add(tile);
                long len = 0; try { len = new FileInfo(it.Path).Length; } catch { }
                var tx = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(new TextBlock { Text = System.IO.Path.GetFileName(it.Path), TextTrimming = TextTrimming.CharacterEllipsis });
                tx.Children.Add(new TextBlock { Text = (it.Folder.Length > 0 ? it.Folder + "  -  " : "") + Fmt(len), Style = Sty("MiCaption"), Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
                Grid.SetColumn(tx, 1); row.Children.Add(tx);
                var rm = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Padding = new Thickness(8), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
                ToolTipService.SetToolTip(rm, "Remove from the list");
                rm.Click += (_, _) => { if (sending != null) return; toSend.Remove(it); RefreshChosen(); };
                Grid.SetColumn(rm, 2); row.Children.Add(rm);
                return row;
            }
            void RefreshChosen()
            {
                preview.Children.Clear();
                clearBtn.Visibility = toSend.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (toSend.Count == 0) { chosen.Text = "No files chosen yet."; return; }
                long size = 0; foreach (var i in toSend) { try { size += new FileInfo(i.Path).Length; } catch { } }
                chosen.Text = $"{toSend.Count} file(s) selected, {Fmt(size)}";
                foreach (var it in toSend.Take(40)) preview.Children.Add(PreviewRow(it));
                if (toSend.Count > 40) preview.Children.Add(Hint($"and {toSend.Count - 40} more file(s)"));
            }
            clearBtn.Click += (_, _) => { if (sending != null) return; toSend.Clear(); RefreshChosen(); };
            chosen.Text = "No files chosen yet.";
            // LEFT = step 1 (what to send). RIGHT = step 2 (which phone). No boxes inside, the page uses the full width.
            var left = new StackPanel { Spacing = 10 };
            left.Children.Add(Head("1", "Choose what to send"));
            left.Children.Add(Hint("Pick files or a folder. You can pick more than once, drag and drop files and folders anywhere on this page, or copy them in File Explorer and press Ctrl+V."));
            left.Children.Add(pick); left.Children.Add(folderBtn); left.Children.Add(chosen); left.Children.Add(previewScroll); left.Children.Add(clearBtn);
            var right = new StackPanel { Spacing = 10 };
            right.Children.Add(Head("2", "Choose the phone"));
            right.Children.Add(Hint("On the phone open Move It and tap PC to Phone. Both must be on the same network."));
            var radar = new Radar();
            try { radar.DeviceLabel = DeviceName; } catch { }
            var radarBox = new Viewbox { Width = 190, Height = 190, Child = radar, Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center };
            right.Children.Add(find); right.Children.Add(radarBox); right.Children.Add(list);
            right.Children.Add(new TextBlock { Text = "Or connect by address", Style = Sty("MiCaption"), Margin = new Thickness(0, 8, 0, 0) });
            right.Children.Add(address); right.Children.Add(direct);
            var cols = new Grid { ColumnSpacing = 48, MinWidth = 640 };
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(left, 0); Grid.SetColumn(right, 1); cols.Children.Add(left); cols.Children.Add(right);
            // while files go to the phone the same particle stage as laptop transfers is shown (real progress only)
            var stage = new ParticleFlow { Outgoing = true, CenterFraction = 0.5 };
            var stageBox = new Border { Height = 240, HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(0), Visibility = Visibility.Collapsed, Background = null, IsHitTestVisible = false };   // empty spacer; the stage itself fills the whole window behind (ToolStageShow)
            var panel = new StackPanel { Spacing = 14, AllowDrop = true, MinHeight = 420, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            panel.DragOver += (_, ev) => { if (sending == null && ev.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) { ev.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy; ev.DragUIOverride.Caption = "Add to the files to send"; } };
            panel.Drop += async (_, ev) =>
            {
                if (sending != null || !ev.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
                var def = ev.GetDeferral();
                try
                {
                    status.Text = "Reading what you dropped...";
                    foreach (var si in await ev.DataView.GetStorageItemsAsync())
                    {
                        if (string.IsNullOrEmpty(si.Path)) continue;
                        if (si is Windows.Storage.StorageFolder) { var root = si.Path; var (found, _) = await Task.Run(() => PhoneSender.ReadFolder(root)); AddItems(found); }
                        else AddItems(new[] { new PhoneItem(si.Path, "") });
                    }
                    RefreshChosen(); status.Text = "";
                }
                catch (Exception ex) { status.Text = "Could not read what you dropped: " + ex.Message; }
                finally { def.Complete(); }
            };
            var headRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
            headRow.Children.Add(new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/android-logo.png")), Width = 52, Height = 52 });
            var headText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            headText.Children.Add(new TextBlock { Text = "Send files to Android", Style = Sty("MiHeading") });
            headText.Children.Add(new TextBlock { Text = "Phone or tablet with the Move It app, over Wi-Fi or a USB cable", Style = Sty("MiCaption"), Opacity = 0.75 });
            headRow.Children.Add(headText);
            panel.Children.Add(headRow);
            // one centred column while sending: [orb in the empty box] -> [line] -> [status text], all centred, max 560 wide. The title above and Close below are centred by the page.
            status.TextAlignment = TextAlignment.Center; status.HorizontalAlignment = HorizontalAlignment.Stretch;
            bar.HorizontalAlignment = HorizontalAlignment.Stretch;
            var below = new StackPanel { MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 12 };
            below.Children.Add(bar); below.Children.Add(status);
            panel.Children.Add(cols); panel.Children.Add(stageBox); panel.Children.Add(below);
            AnchorOrb(stage, ToolStage, stageBox);

            async Task Send(PhoneFound phone)
            {
                if (sending != null) return;
                if (toSend.Count == 0) { status.Text = "Choose files or a folder first."; return; }
                var cts = new CancellationTokenSource(); sending = cts;
                pick.IsEnabled = folderBtn.IsEnabled = find.IsEnabled = direct.IsEnabled = false; list.Visibility = Visibility.Collapsed;
                radar.Stop(); radarBox.Visibility = Visibility.Collapsed;
                cols.Visibility = Visibility.Collapsed; stageBox.Visibility = Visibility.Visible; headRow.Visibility = Visibility.Collapsed; ToolStageShow(stage, true);
                bool began = false, okEnd = false;
                try { stage.Start(); stage.SetDevice("Phone"); stage.Connect(); } catch { }
                bar.Value = 0; bar.Visibility = Visibility.Visible; status.Text = $"Connecting to {phone.Name}...";
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var progress = new Progress<PhoneProgress>(p =>
                {
                    if (sending != cts) return;
                    bar.Value = p.Total > 0 ? 1000.0 * p.Done / p.Total : 0;
                    if (!began && p.Done > 0) { began = true; stage.BeginTransfer(); }
                    stage.SetProgress(p.Total > 0 ? 100.0 * p.Done / p.Total : 0);
                    double speed = p.Done / Math.Max(0.001, watch.Elapsed.TotalSeconds);
                    status.Text = $"{Fmt(p.Done)} of {Fmt(p.Total)}  -  {Fmt(speed)}/s" + (p.File.Length > 0 ? $"\n{p.Index} of {p.Count}: {p.File}" : "\nFinishing on the phone...");
                });
                var queue = DispatcherQueue;
                var snapshot = toSend.ToList();
                string me = DeviceName, result;
                try
                {
                    result = await Task.Run(() => PhoneSender.SendAsync(phone.Ip, phone.Port, me, code, snapshot,
                        t => queue.TryEnqueue(() => { if (sending == cts) status.Text = t; }), progress, cts.Token));
                }
                catch (OperationCanceledException) { result = cts.IsCancellationRequested ? "Transfer cancelled." : "The phone did not answer in time."; }
                catch (Exception ex) { result = "Transfer failed: " + ex.Message + "\nCheck that the phone shows Ready to Receive."; }
                okEnd = result.StartsWith("Transfer completed", StringComparison.Ordinal);
                if (okEnd) stage.Complete(); else stage.Error();
                sending = null; cts.Dispose();
                status.Text = result; bar.Visibility = Visibility.Collapsed;
                pick.IsEnabled = folderBtn.IsEnabled = find.IsEnabled = direct.IsEnabled = true; list.Visibility = Visibility.Visible;
                // the finished (or failed) stage stays visible for a moment, then the choices come back
                await Task.Delay(okEnd ? 2200 : 1500);
                try { stage.Stop(); } catch { }
                ToolStageShow(null, false); headRow.Visibility = Visibility.Visible;
                stageBox.Visibility = Visibility.Collapsed; cols.Visibility = Visibility.Visible;
            }

            pick.Click += async (_, _) =>
            {
                try
                {
                    var picker = Init(new FileOpenPicker()); picker.FileTypeFilter.Add("*");
                    var got = await picker.PickMultipleFilesAsync();
                    if (got == null || got.Count == 0) return;
                    AddItems(got.Where(f => !string.IsNullOrEmpty(f.Path)).Select(f => new PhoneItem(f.Path, "")));
                    RefreshChosen();
                }
                catch (Exception ex) { status.Text = "Could not read the files: " + ex.Message; }
            };
            folderBtn.Click += async (_, _) =>
            {
                try
                {
                    var picker = Init(new FolderPicker()); picker.FileTypeFilter.Add("*");
                    var folder = await picker.PickSingleFolderAsync();
                    if (folder == null || string.IsNullOrEmpty(folder.Path)) return;
                    status.Text = "Reading the folder...";
                    string root = folder.Path;
                    var (found, bytes) = await Task.Run(() => PhoneSender.ReadFolder(root));
                    AddItems(found); RefreshChosen();
                    status.Text = toSend.Count >= PhoneSender.MaxFiles ? "Only the first files of this folder are listed (limit reached)." : "";
                }
                catch (Exception ex) { status.Text = "Could not read the folder: " + ex.Message; }
            };
            find.Click += async (_, _) =>
            {
                find.IsEnabled = false; list.Children.Clear(); status.Text = "Searching...";
                radarBox.Visibility = Visibility.Visible; try { radar.Start(); } catch { }
                var queue = DispatcherQueue; var token = finding.Token;
                try
                {
                    await Task.Run(() => PhoneSender.FindAsync(phone => queue.TryEnqueue(() =>
                    {
                        var b = new Button { Content = $"Send to {phone.Name}  ({phone.Ip})", Style = Sty("MiButton"), HorizontalAlignment = HorizontalAlignment.Stretch };
                        b.Click += async (_, _) => await Send(phone);
                        list.Children.Add(b);
                    }), token));
                    if (sending == null) status.Text = list.Children.Count == 0 ? "No phone found. Type the address shown on the phone." : "Choose the phone.";
                }
                catch (Exception ex) { status.Text = "Search failed: " + ex.Message; }
                try { radar.Stop(); } catch { }
                radarBox.Visibility = Visibility.Collapsed;
                if (sending == null) find.IsEnabled = true;
            };
            direct.Click += async (_, _) =>
            {
                var ip = address.Text.Trim();
                if (ip.Length > 0) await Send(new PhoneFound(ip, ip, PhoneSender.DefaultPort));
            };
            // Close or Back while sending cancels the transfer and leaves the page
            // Ctrl+V: files or folders copied in File Explorer are added the same way as dropped ones
            async Task PasteItems(IReadOnlyList<Windows.Storage.IStorageItem> items)
            {
                if (sending != null) return;
                try
                {
                    status.Text = "Reading what you pasted...";
                    foreach (var si in items)
                    {
                        if (string.IsNullOrEmpty(si.Path)) continue;
                        if (si is Windows.Storage.StorageFolder) { var root = si.Path; var (found, _) = await Task.Run(() => PhoneSender.ReadFolder(root)); AddItems(found); }
                        else AddItems(new[] { new PhoneItem(si.Path, "") });
                    }
                    RefreshChosen(); status.Text = "";
                }
                catch (Exception ex) { status.Text = "Could not read what you pasted: " + ex.Message; }
            }
            await ShowToolPage("Send files to Android", panel, () => toolPaste = PasteItems, () => { sending?.Cancel(); try { radar.Stop(); stage.Stop(); } catch { } ToolStageShow(null, false); });
        }
        finally { finding.Cancel(); sending?.Cancel(); dialogOpen = false; }
    }
}
