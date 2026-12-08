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

        int n = top.Count; int last = HeaderRow + n;   // last chart row on the Summary sheet
        string chart = H + "<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"" + NsRel + "\"><c:chart>"
            + "<c:title><c:tx><c:rich><a:bodyPr/><a:p><a:r><a:t>Biggest folders (GB)</a:t></a:r></a:p></c:rich></c:tx><c:overlay val=\"0\"/></c:title><c:autoTitleDeleted val=\"0\"/>"
            + "<c:plotArea><c:layout/><c:barChart><c:barDir val=\"bar\"/><c:grouping val=\"clustered\"/><c:varyColors val=\"0\"/>"
            + $"<c:ser><c:idx val=\"0\"/><c:order val=\"0\"/><c:tx><c:strRef><c:f>Summary!$C${HeaderRow}</c:f></c:strRef></c:tx><c:spPr><a:solidFill><a:srgbClr val=\"" + (branded ? "3E91FF" : "4472C4") + "\"/></a:solidFill></c:spPr><c:invertIfNegative val=\"0\"/>"
            + $"<c:cat><c:strRef><c:f>Summary!$B${HeaderRow + 1}:$B${last}</c:f></c:strRef></c:cat><c:val><c:numRef><c:f>Summary!$C${HeaderRow + 1}:$C${last}</c:f></c:numRef></c:val></c:ser>"
            + "<c:dLbls><c:numFmt formatCode=\"#,##0.00\" sourceLinked=\"0\"/><c:showLegendKey val=\"0\"/><c:showVal val=\"1\"/><c:showCatName val=\"0\"/><c:showSerName val=\"0\"/><c:showPercent val=\"0\"/><c:showBubbleSize val=\"0\"/></c:dLbls><c:gapWidth val=\"40\"/><c:axId val=\"111\"/><c:axId val=\"222\"/></c:barChart>"
            + "<c:catAx><c:axId val=\"111\"/><c:scaling><c:orientation val=\"maxMin\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"l\"/><c:crossAx val=\"222\"/></c:catAx>"
            + "<c:valAx><c:axId val=\"222\"/><c:scaling><c:orientation val=\"minMax\"/></c:scaling><c:delete val=\"0\"/><c:axPos val=\"b\"/><c:numFmt formatCode=\"#,##0\" sourceLinked=\"0\"/><c:crossAx val=\"111\"/></c:valAx>"
            + "</c:plotArea><c:plotVisOnly val=\"1\"/></c:chart></c:chartSpace>";
        // Summary drawing: the chart (right of the table, from F4) and, when the logo file was found, the logo (rId2)
        string chartAnchor = "<xdr:twoCellAnchor><xdr:from><xdr:col>5</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>3</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:from><xdr:to><xdr:col>15</xdr:col><xdr:colOff>0</xdr:colOff><xdr:row>25</xdr:row><xdr:rowOff>0</xdr:rowOff></xdr:to>"
            + "<xdr:graphicFrame macro=\"\"><xdr:nvGraphicFramePr><xdr:cNvPr id=\"2\" name=\"Chart\"/><xdr:cNvGraphicFramePr/></xdr:nvGraphicFramePr><xdr:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/></xdr:xfrm>"
            + "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/chart\"><c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:r=\"" + NsRel + "\" r:id=\"rId1\"/></a:graphicData></a:graphic></xdr:graphicFrame><xdr:clientData/></xdr:twoCellAnchor>";
        bool hasChart = n > 0;
        string drawing1 = DrawingOpen + (hasChart ? chartAnchor : "") + (hasLogo ? LogoAnchor(3, "rId2") : "") + "</xdr:wsDr>";
        string drawingLogo = DrawingOpen + LogoAnchor(2, "rId1") + "</xdr:wsDr>";   // Folders and Big files: only the logo (rId1)
        bool draw1 = hasChart || hasLogo;

        string styles = H + $"<styleSheet xmlns=\"{NsMain}\">"
            + "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"#,##0.00\"/></numFmts>"
            + "<fonts count=\"6\">"
            + "<font><sz val=\"11\"/><name val=\"Calibri\"/></font>"                                                     // 0 normal
            + "<font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font>"                                                 // 1 bold
            + "<font><b/><sz val=\"20\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>"                        // 2 band title: white
            + "<font><sz val=\"11\"/><color rgb=\"FF3E91FF\"/><name val=\"Calibri\"/></font>"                            // 3 band line: app accent blue
            + "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>"                        // 4 header: white
            + "<font><i/><sz val=\"9\"/><color rgb=\"FF8A93A3\"/><name val=\"Calibri\"/></font>"                         // 5 footer: grey
            + "</fonts>"
            + "<fills count=\"4\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>"
            + "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF101114\"/><bgColor indexed=\"64\"/></patternFill></fill>"   // 2 band: the app's dark background
            + "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1A73E8\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>"   // 3 header: the app's accent blue
            + "<borders count=\"2\"><border><left/><right/><top/><bottom/><diagonal/></border>"
            + "<border><left/><right/><top/><bottom style=\"thin\"><color rgb=\"FFE1E5EB\"/></bottom><diagonal/></border></borders>"
            + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
            + "<cellXfs count=\"10\">"
            + "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>"                                                                                                  // 0 default
            + "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>"                                                                                  // 1 bold
            + "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\"/></xf>"           // 2 title
            + "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\"/></xf>"           // 3 band
            + "<xf numFmtId=\"0\" fontId=\"4\" fillId=\"3\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\"/></xf>"           // 4 header
            + "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyBorder=\"1\"/>"                                                                                // 5 text
            + "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\"/>"                                                      // 6 number, 1 decimal
            + "<xf numFmtId=\"1\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\"/>"                                                        // 7 whole number
            + "<xf numFmtId=\"0\" fontId=\"5\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>"                                                                                  // 8 footer
            + "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyBorder=\"1\"/>"                                                                // 9 label (bold, line)
            + "</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";

        string core = H + "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">"
            + $"<dc:title>{(branded ? Title : "Storage report")}</dc:title>{(branded ? "<dc:creator>Move It</dc:creator>" : "")}<dcterms:created xsi:type=\"dcterms:W3CDTF\">{when.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", Inv)}</dcterms:created></cp:coreProperties>";

        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string text) { var en = zip.CreateEntry(name); using var w = new StreamWriter(en.Open(), new UTF8Encoding(false)); w.Write(text); }
        void AddBytes(string name, byte[] data) { var en = zip.CreateEntry(name); using var s = en.Open(); s.Write(data, 0, data.Length); }
        string CT(string part, string type) => $"<Override PartName=\"{part}\" ContentType=\"{type}\"/>";
        Add("[Content_Types].xml", H + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>"
            + (hasLogo ? "<Default Extension=\"png\" ContentType=\"image/png\"/>" : "")
            + CT("/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")
            + CT("/xl/worksheets/sheet1.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")
            + CT("/xl/worksheets/sheet2.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")
            + CT("/xl/worksheets/sheet3.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")
            + CT("/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")
            + (draw1 ? CT("/xl/drawings/drawing1.xml", "application/vnd.openxmlformats-officedocument.drawing+xml") : "")
            + (hasLogo ? CT("/xl/drawings/drawing2.xml", "application/vnd.openxmlformats-officedocument.drawing+xml") + CT("/xl/drawings/drawing3.xml", "application/vnd.openxmlformats-officedocument.drawing+xml") : "")
            + (hasChart ? CT("/xl/charts/chart1.xml", "application/vnd.openxmlformats-officedocument.drawingml.chart+xml") : "")
            + CT("/docProps/core.xml", "application/vnd.openxmlformats-package.core-properties+xml") + "</Types>");
        Add("_rels/.rels", H + $"<Relationships xmlns=\"{NsPkgRel}\"><Relationship Id=\"rId1\" Type=\"{NsRel}/officeDocument\" Target=\"xl/workbook.xml\"/>"
            + "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/></Relationships>");
        Add("docProps/core.xml", core);
        Add("xl/workbook.xml", H + $"<workbook xmlns=\"{NsMain}\" xmlns:r=\"{NsRel}\"><sheets><sheet name=\"Summary\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"Folders\" sheetId=\"2\" r:id=\"rId2\"/><sheet name=\"Big files\" sheetId=\"3\" r:id=\"rId3\"/></sheets></workbook>");
        Add("xl/_rels/workbook.xml.rels", H + $"<Relationships xmlns=\"{NsPkgRel}\">"
            + $"<Relationship Id=\"rId1\" Type=\"{NsRel}/worksheet\" Target=\"worksheets/sheet1.xml\"/>"
            + $"<Relationship Id=\"rId2\" Type=\"{NsRel}/worksheet\" Target=\"worksheets/sheet2.xml\"/>"
            + $"<Relationship Id=\"rId3\" Type=\"{NsRel}/worksheet\" Target=\"worksheets/sheet3.xml\"/>"
            + $"<Relationship Id=\"rId4\" Type=\"{NsRel}/styles\" Target=\"styles.xml\"/></Relationships>");
        Add("xl/styles.xml", styles);
        Add("xl/worksheets/sheet1.xml", SheetXml(summary, draw1, true, created, footer, branded));
        Add("xl/worksheets/sheet2.xml", SheetXml(folders, hasLogo, false, created, footer, branded));
        Add("xl/worksheets/sheet3.xml", SheetXml(files, hasLogo, false, created, footer, branded));
        string SheetRels(int d) => H + $"<Relationships xmlns=\"{NsPkgRel}\"><Relationship Id=\"rId1\" Type=\"{NsRel}/drawing\" Target=\"../drawings/drawing{d}.xml\"/></Relationships>";
        if (draw1) Add("xl/worksheets/_rels/sheet1.xml.rels", SheetRels(1));
        if (hasLogo) { Add("xl/worksheets/_rels/sheet2.xml.rels", SheetRels(2)); Add("xl/worksheets/_rels/sheet3.xml.rels", SheetRels(3)); }
        if (draw1)
        {
            Add("xl/drawings/drawing1.xml", drawing1);
            Add("xl/drawings/_rels/drawing1.xml.rels", H + $"<Relationships xmlns=\"{NsPkgRel}\">"
                + (hasChart ? $"<Relationship Id=\"rId1\" Type=\"{NsRel}/chart\" Target=\"../charts/chart1.xml\"/>" : "")
                + (hasLogo ? $"<Relationship Id=\"rId2\" Type=\"{NsRel}/image\" Target=\"../media/image1.png\"/>" : "") + "</Relationships>");
        }
        if (hasLogo)
        {
            foreach (var d in new[] { 2, 3 })
            {
                Add($"xl/drawings/drawing{d}.xml", drawingLogo);
                Add($"xl/drawings/_rels/drawing{d}.xml.rels", H + $"<Relationships xmlns=\"{NsPkgRel}\"><Relationship Id=\"rId1\" Type=\"{NsRel}/image\" Target=\"../media/image1.png\"/></Relationships>");
            }
            AddBytes("xl/media/image1.png", logo!);
        }
        if (hasChart) Add("xl/charts/chart1.xml", chart);
    }
}
