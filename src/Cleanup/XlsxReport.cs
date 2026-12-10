using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace MoveIt;

// Excel (.xlsx) version of the Storage manager report: a "Summary" sheet with a bar chart of the biggest folders,
// a "Folders" sheet and a "Big files" sheet. Written by hand (an .xlsx is a zip of XML files), so no extra package is needed.
// Every sheet is branded the same way: a dark band with the Move It logo (Assets\logo.png), the title "Move It - Storage report",
// a "Created with Move It | date | device" line, a header row in the app's blue (frozen), a footer line, and a print footer.
// Settings > Clean up > "Move It branding in Excel reports" (off): the same layout without logo, colour band, Move It text and footer line (plain bold header).
// Layout of every sheet: column A = narrow logo column, data from column B, rows 1-2 = band, row 3 = spacer, row 4 = header, data from row 5.
public static class XlsxReport
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static string E(string s) => SecurityElement.Escape(s) ?? "";
    static string Col(int i) => ((char)('A' + i)).ToString();

    const string H = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";
    const string NsMain = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    const string NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    const string NsPkgRel = "http://schemas.openxmlformats.org/package/2006/relationships";
    const string Title = "Move It - Storage report";

    // cell styles = index in cellXfs of styles.xml below
    const int SBold = 1, STitle = 2, SBand = 3, SHead = 4, SText = 5, SNum = 6, SInt = 7, SFoot = 8, SKey = 9, SText0 = 0;   // SText0 = plain, no border
    const int HeaderRow = 4;   // first data row is HeaderRow + 1

    sealed class Sheet
    {
        public readonly List<List<object>> Rows = new();   // Rows[0] = header row
        public int[] Widths = Array.Empty<int>();          // widths of the data columns B, C, ...
        public int KvFrom = int.MaxValue;                  // rows from here on are "label | value" lines (the label is bold)
    }

    static void Cell(StringBuilder sb, int c, int r, object? v, int st)
    {
        string a = Col(c) + r;
        if (v is double || v is long || v is int)
            sb.Append($"<c r=\"{a}\" s=\"{st}\"><v>{Convert.ToDouble(v, Inv).ToString("0.##", Inv)}</v></c>");
        else if (v is string t && t.Length > 0)
            sb.Append($"<c r=\"{a}\" s=\"{st}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{E(t)}</t></is></c>");
        else
            sb.Append($"<c r=\"{a}\" s=\"{st}\"/>");   // styled but empty (keeps the band / header colour, lets long text run over it)
    }

    static string SheetXml(Sheet sh, bool drawing, bool selected, string created, string footer, bool branded)
    {
        int cols = sh.Widths.Length + 1;   // + the narrow logo column A
        var sb = new StringBuilder(H + $"<worksheet xmlns=\"{NsMain}\" xmlns:r=\"{NsRel}\">");
        sb.Append("<sheetPr><pageSetUpPr fitToPage=\"1\"/></sheetPr>");
        sb.Append("<sheetViews><sheetView showGridLines=\"0\"" + (selected ? " tabSelected=\"1\"" : "") + " workbookViewId=\"0\">"
            + $"<pane ySplit=\"{HeaderRow}\" topLeftCell=\"A{HeaderRow + 1}\" activePane=\"bottomLeft\" state=\"frozen\"/>"
            + $"<selection pane=\"bottomLeft\" activeCell=\"B{HeaderRow + 1}\" sqref=\"B{HeaderRow + 1}\"/></sheetView></sheetViews>");
        sb.Append("<sheetFormatPr defaultRowHeight=\"15\"/>");
        sb.Append("<cols><col min=\"1\" max=\"1\" width=\"10\" customWidth=\"1\"/>");
        for (int i = 0; i < sh.Widths.Length; i++) sb.Append($"<col min=\"{i + 2}\" max=\"{i + 2}\" width=\"{sh.Widths[i]}\" customWidth=\"1\"/>");
        sb.Append("</cols><sheetData>");

        // rows 1-2: the brand band (title + "created with" line), every column filled so the band runs across the sheet
        void Band(int row, double ht, string? text, int textStyle)
        {
            sb.Append($"<row r=\"{row}\" ht=\"{ht.ToString(Inv)}\" customHeight=\"1\">");
            for (int c = 0; c < cols; c++) Cell(sb, c, row, c == 1 ? text : null, c == 1 ? textStyle : SBand);
            sb.Append("</row>");
        }
        if (branded)
        {
            Band(1, 34, Title, STitle);
            Band(2, 22, created, SBand);
        }
        else
        {
            // branding off: the same rows 1-2 (so the header row and the chart stay where they are), but plain text, no colour band, no Move It name
            sb.Append("<row r=\"1\" ht=\"24\" customHeight=\"1\">"); Cell(sb, 1, 1, "Storage report", SBold); sb.Append("</row>");
            sb.Append("<row r=\"2\">"); Cell(sb, 1, 2, created, SText0); sb.Append("</row>");
        }
        sb.Append("<row r=\"3\" ht=\"8\" customHeight=\"1\"/>");

        for (int r = 0; r < sh.Rows.Count; r++)
        {
            var row = sh.Rows[r]; int rn = HeaderRow + r;
            if (row.Count == 0) { sb.Append($"<row r=\"{rn}\"/>"); continue; }
            sb.Append(r == 0 ? $"<row r=\"{rn}\" ht=\"22\" customHeight=\"1\">" : $"<row r=\"{rn}\">");
            for (int c = 0; c < row.Count; c++)
            {
                var v = row[c];
                int st = r == 0 ? (branded ? SHead : SKey) : (r >= sh.KvFrom && c == 0) ? SKey : (v is double) ? SNum : (v is int || v is long) ? SInt : SText;
                Cell(sb, c + 1, rn, v, st);
            }
            sb.Append("</row>");
        }
        if (branded) { int fr = HeaderRow + sh.Rows.Count + 1; sb.Append($"<row r=\"{fr}\">"); Cell(sb, 1, fr, footer, SFoot); sb.Append("</row>"); }
        sb.Append("</sheetData>");
        sb.Append("<pageMargins left=\"0.5\" right=\"0.5\" top=\"0.6\" bottom=\"0.7\" header=\"0.3\" footer=\"0.3\"/>");
        sb.Append("<pageSetup paperSize=\"9\" orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"0\"/>");
        sb.Append(branded ? "<headerFooter><oddFooter>&amp;LCreated with Move It&amp;RPage &amp;P of &amp;N</oddFooter></headerFooter>" : "<headerFooter><oddFooter>&amp;RPage &amp;P of &amp;N</oddFooter></headerFooter>");
        if (drawing) sb.Append("<drawing r:id=\"rId1\"/>");
        sb.Append("</worksheet>");
        return sb.ToString();
    }

    // the logo in the band, top-left (64 x 64 px = 609600 EMU), anchored to cell A1
    static string LogoAnchor(int id, string rid)
        => "<xdr:oneCellAnchor><xdr:from><xdr:col>0</xdr:col><xdr:colOff>57150</xdr:colOff><xdr:row>0</xdr:row><xdr:rowOff>63500</xdr:rowOff></xdr:from><xdr:ext cx=\"609600\" cy=\"609600\"/>"
         + $"<xdr:pic><xdr:nvPicPr><xdr:cNvPr id=\"{id}\" name=\"Move It logo\" descr=\"Move It logo\"/><xdr:cNvPicPr><a:picLocks noChangeAspect=\"1\"/></xdr:cNvPicPr></xdr:nvPicPr>"
         + $"<xdr:blipFill><a:blip r:embed=\"{rid}\"/><a:stretch><a:fillRect/></a:stretch></xdr:blipFill>"
         + "<xdr:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"609600\" cy=\"609600\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></xdr:spPr></xdr:pic><xdr:clientData/></xdr:oneCellAnchor>";

    const string DrawingOpen = H + "<xdr:wsDr xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"" + NsRel + "\">";

    static byte[]? LoadLogo()
    {
        try
        {
            var p = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");   // the app's own logo, copied next to the exe (MoveIt.csproj: Assets\**)
            if (!File.Exists(p)) return null;
            var b = File.ReadAllBytes(p);
            return b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 ? b : null;   // only a real PNG goes into the file
        }
        catch { return null; }
    }

    public static void Write(string path, SpaceNode root, string rootPath, IEnumerable<SpaceFile> bigFiles, long? driveTotal, long? driveFree, DateTime when, string device = "", bool branded = true)
    {
        double Mb(long b) => Math.Round(b / 1073741824.0, 2);   // shown in GB
        var top = root.Children.Where(c => c.Size > 0).OrderByDescending(c => c.Size).Take(10).ToList();
        long rootSize = Math.Max(1, root.Size);
        string stamp = when.ToString("yyyy-MM-dd HH:mm", Inv);
        string created = (branded ? "Created with Move It  |  " : "") + stamp + (string.IsNullOrWhiteSpace(device) ? "" : "  |  " + device.Trim());
        string footer = "Move It - Storage report  |  Created with Move It  |  " + stamp;
        var logo = branded ? LoadLogo() : null; bool hasLogo = logo != null;

        var summary = new Sheet { Widths = new[] { 34, 16, 12 } };
        summary.Rows.Add(new() { "Folder", "Size (GB)", "Share (%)" });
        foreach (var c in top) summary.Rows.Add(new() { c.Name, Mb(c.Size), Math.Round(c.Size * 100.0 / rootSize, 1) });
        summary.Rows.Add(new());
        summary.KvFrom = summary.Rows.Count;
        summary.Rows.Add(new() { "Scanned", rootPath });
        summary.Rows.Add(new() { "Date", stamp });
        summary.Rows.Add(new() { "Total found (GB)", Mb(root.Size) });
        if (driveTotal is { } t && driveFree is { } f)
        {
            summary.Rows.Add(new() { "Drive size (GB)", Mb(t) });
            summary.Rows.Add(new() { "Drive free (GB)", Mb(f) });
        }

        var folders = new Sheet { Widths = new[] { 70, 14, 12, 10 } };
        folders.Rows.Add(new() { "Folder", "Size (GB)", "Share (%)", "Level" });
        void Walk(SpaceNode n, int depth)
        {
            foreach (var c in n.Children.Where(c => c.Size >= SpaceReport.MinFolderSize).OrderByDescending(c => c.Size))
            {
                folders.Rows.Add(new() { c.FullPath, Mb(c.Size), Math.Round(c.Size * 100.0 / rootSize, 1), depth + 1 });
                if (depth + 1 < SpaceReport.MaxDepth) Walk(c, depth + 1);
            }
        }
        Walk(root, 0);

        var files = new Sheet { Widths = new[] { 80, 14, 18 } };
        files.Rows.Add(new() { "File", "Size (GB)", "Last changed" });
        foreach (var x in bigFiles.OrderByDescending(x => x.Size)) files.Rows.Add(new() { x.FullPath, Mb(x.Size), x.Modified.ToString("yyyy-MM-dd", Inv) });

        // the same light dashboard with branding on or off; off = no logo, no Move It name, no footer
        {
            XlsxTemplate.Write(path, branded, $"{rootPath}  |  {stamp}  |  {device}", branded ? "Created with Move It" : "", logo,
                top.Select(c => (c.Name, Mb(c.Size))), driveTotal is { } dt ? Mb(dt) : null, driveFree is { } df ? Mb(df) : null, Mb(root.Size),
                folders.Rows.Skip(1), files.Rows.Skip(1));
            return;
        }
    }
}
