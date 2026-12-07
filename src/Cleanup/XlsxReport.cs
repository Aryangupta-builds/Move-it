using System.IO.Compression;
using System.Security;
using System.Text;

namespace MoveIt;

// Excel (.xlsx) version of the Storage manager report: a "Summary" sheet with a bar chart of the biggest folders,
// a "Folders" sheet and a "Big files" sheet. Written by hand (an .xlsx is a zip of XML files), so no extra package is needed.
public static class XlsxReport
{
    static string E(string s) => SecurityElement.Escape(s) ?? "";
    static string Col(int i) => ((char)('A' + i)).ToString();

    sealed class Sheet
    {
        public readonly List<List<object>> Rows = new();
        public int[] Widths = Array.Empty<int>();
    }

    static string SheetXml(Sheet sh, bool drawing)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        if (sh.Widths.Length > 0)
        {
            sb.Append("<cols>");
            for (int i = 0; i < sh.Widths.Length; i++) sb.Append($"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{sh.Widths[i]}\" customWidth=\"1\"/>");
            sb.Append("</cols>");
        }
        sb.Append("<sheetData>");
        for (int r = 0; r < sh.Rows.Count; r++)
        {
            sb.Append($"<row r=\"{r + 1}\">");
            for (int c = 0; c < sh.Rows[r].Count; c++)
            {
                var v = sh.Rows[r][c]; string cell = Col(c) + (r + 1);
                string st = r == 0 ? " s=\"1\"" : "";
                if (v is double || v is long || v is int) sb.Append($"<c r=\"{cell}\"{st} t=\"n\"><v>{Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}</v></c>");
                else sb.Append($"<c r=\"{cell}\"{st} t=\"inlineStr\"><is><t xml:space=\"preserve\">{E(v?.ToString() ?? "")}</t></is></c>");
            }
            sb.Append("</row>");
        }
        sb.Append("</sheetData>");
        if (drawing) sb.Append("<drawing r:id=\"rId1\"/>");
        sb.Append("</worksheet>");
        return sb.ToString();
    }

    public static void Write(string path, SpaceNode root, string rootPath, IEnumerable<SpaceFile> bigFiles, long? driveTotal, long? driveFree, DateTime when)
    {
        double Mb(long b) => Math.Round(b / 1048576.0, 1);
        var top = root.Children.Where(c => c.Size > 0).OrderByDescending(c => c.Size).Take(10).ToList();
        long rootSize = Math.Max(1, root.Size);

        var summary = new Sheet { Widths = new[] { 34, 16, 12 } };
        summary.Rows.Add(new() { "Folder", "Size (MB)", "Share (%)" });
        foreach (var c in top) summary.Rows.Add(new() { c.Name, Mb(c.Size), Math.Round(c.Size * 100.0 / rootSize, 1) });
        summary.Rows.Add(new() { "", "", "" });
        summary.Rows.Add(new() { "Scanned", rootPath, "" });
        summary.Rows.Add(new() { "Date", when.ToString("yyyy-MM-dd HH:mm"), "" });
        summary.Rows.Add(new() { "Total found (MB)", Mb(root.Size), "" });
        if (driveTotal is { } t && driveFree is { } f)
        {
            summary.Rows.Add(new() { "Drive size (MB)", Mb(t), "" });
            summary.Rows.Add(new() { "Drive free (MB)", Mb(f), "" });
        }

        var folders = new Sheet { Widths = new[] { 70, 14, 12, 10 } };
        folders.Rows.Add(new() { "Folder", "Size (MB)", "Share (%)", "Level" });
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
        files.Rows.Add(new() { "File", "Size (MB)", "Last changed" });
        foreach (var x in bigFiles.OrderByDescending(x => x.Size)) files.Rows.Add(new() { x.FullPath, Mb(x.Size), x.Modified.ToString("yyyy-MM-dd") });

        int n = top.Count;
        string chart = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><c:chart>"
            + "<c:title><c:tx><c:rich><a:bodyPr/><a:p><a:r><a:t>Biggest folders (MB)</a:t></a:r></a:p></c:rich></c:tx><c:overlay val=\"0\"/></c:title><c:autoTitleDeleted val=\"0\"/>"
            + "<c:plotArea><c:layout/><c:barChart><c:barDir val=\"bar\"/><c:grouping val=\"clustered\"/><c:varyColors val=\"0\"/>"
            + $"<c:ser><c:idx val=\"0\"/><c:order val=\"0\"/><c:tx><c:strRef><c:f>Summary!$B$1</c:f></c:strRef></c:tx><c:spPr><a:solidFill><a:srgbClr val=\"3E91FF\"/></a:solidFill></c:spPr><c:invertIfNegative val=\"0\"/>"
            + $"<c:cat><c:strRef><c:f>Summary!$A$2:$A${n + 1}</c:f></c:strRef></c:cat><c:val><c:numRef><c:f>Summary!$B$2:$B${n + 1}</c:f></c:numRef></c:val></c:ser>"
            + "<c:gapWidth val=\"60\"/><c:axId val=\"111\"/><c:axId val=\"222\"/></c:barChart>"
            + "<c:catAx><c:axId val=\"111\"/><c:scaling><c:orientation val=\"maxMin\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"l\"/><c:crossAx val=\"222\"/></c:catAx>"
            + "<c:valAx><c:axId val=\"222\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"b\"/><c:majorGridlines/><c:crossAx val=\"111\"/></c:valAx>"
            + "</c:plotArea><c:plotVisOnly val=\"1\"/></c:chart></c:chartSpace>";
        string drawing = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><xdr:wsDr xmlns:xdr=\"http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\">"
            + "<xdr:twoCellAnchor><xdr:from><xdr:col>4</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>0</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from><xdr:to><xdr:col>14</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>22</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>"
            + "<xdr:graphicFrame macro=\"\"><xdr:nvGraphicFramePr><xdr:cNvPr id=\"2\" name=\"Chart\"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></xdr:xfrm>"
            + "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\"><c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" r:id=\"rId1\"/></a:graphicData></a:graphic></xdr:graphicFrame><xdr:clientData/></xdr:twoCellAnchor></xdr:wsDr>";
        string styles = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs><cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs></styleSheet>";

        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string text) { var en = zip.CreateEntry(name); using var w = new StreamWriter(en.Open(), new UTF8Encoding(false)); w.Write(text); }
        const string H = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";
        Add("[Content_Types].xml", H + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>"
            + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
            + "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
            + "<Override PartName=\"/xl/worksheets/sheet2.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
            + "<Override PartName=\"/xl/worksheets/sheet3.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>"
            + "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>"
            + "<Override PartName=\"/xl/drawings/drawing1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawing+xml\"/>"
            + "<Override PartName=\"/xl/charts/chart1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.drawingml.chart+xml\"/></Types>");
        Add("_rels/.rels", H + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Add("xl/workbook.xml", H + "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Summary\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Folders\" sheetId=\"2\" r:id=\"rId2\"/><sheet name=\"Big files\" sheetId=\"3\" r:id=\"rId3\"/></sheets></workbook>");
        Add("xl/_rels/workbook.xml.rels", H + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>"
            + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/>"
            + "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet3.xml\"/>"
            + "<Relationship Id=\"rId4\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
        Add("xl/styles.xml", styles);
        Add("xl/worksheets/sheet1.xml", SheetXml(summary, n > 0));
        Add("xl/worksheets/sheet2.xml", SheetXml(folders, false));
        Add("xl/worksheets/sheet3.xml", SheetXml(files, false));
        Add("xl/worksheets/_rels/sheet1.xml.rels", H + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing\" Target=\"../drawings/drawing1.xml\"/></Relationships>");
        Add("xl/drawings/drawing1.xml", drawing);
        Add("xl/drawings/_rels/drawing1.xml.rels", H + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart\" Target=\"../charts/chart1.xml\"/></Relationships>");
        Add("xl/charts/chart1.xml", chart);
    }
}
