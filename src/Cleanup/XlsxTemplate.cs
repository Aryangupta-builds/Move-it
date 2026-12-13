using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace MoveIt;

// Branded Excel report (light dashboard). The layout is a ready-made workbook (Data below); only the numbers and texts are filled in.
static class XlsxTemplate
{
    static string E(string s) => SecurityElement.Escape(new string(s.Where(c => c >= ' ' && !char.IsSurrogate(c)).ToArray())) ?? "";

    public static void Write(string path, bool branded, string info, string footer, byte[]? logo, IEnumerable<(string Name, double Gb)> top,
        double? driveGb, double? freeGb, double foundGb, IEnumerable<IEnumerable<object?>> folders, IEnumerable<IEnumerable<object?>> files)
    {
        var ms = new MemoryStream();
        var template = Convert.FromBase64String(Data);
        ms.Write(template, 0, template.Length);
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, true))
        {
            string Read(string name) { using var r = new StreamReader(zip.GetEntry(name)!.Open()); return r.ReadToEnd(); }
            void Put(string name, byte[] bytes)
            {
                zip.GetEntry(name)!.Delete();
                using var s = zip.CreateEntry(name).Open();
                s.Write(bytes, 0, bytes.Length);
            }
            void Text(string name, string xml) => Put(name, new UTF8Encoding(false).GetBytes(xml));

            var sheet1 = Read("xl/worksheets/sheet1.xml").Replace("Move It  |  Storage Dashboard", branded ? "Move It  |  Storage Dashboard" : "Storage Dashboard").Replace("{{INFO}}", E(info)).Replace("{{FOOT}}", E(footer));
            // The dashboard cells are formulas. A file opened from the web / e-mail (Excel Protected View) or on a phone shows them EMPTY until
            // Excel recalculates, so the answer is written into every formula cell as well (the "cached value"). Excel still recalculates on open.
            var fileList = files.Select(r => r.ToList()).ToList();
            var cache = new Dictionary<string, (string? S, double? N)>();
            (string? S, double? N) Sv(string v) => (v, null); (string? S, double? N) Nv(double v) => (null, v);
            cache["B6"] = driveGb is { } dg0 ? Nv(dg0) : Sv("-");
            cache["G6"] = driveGb is { } dg1 ? Nv(Math.Round(dg1 - (freeGb ?? 0), 2)) : Sv("-");
            cache["L6"] = freeGb is { } fg0 ? Nv(fg0) : Sv("-");
            cache["Q6"] = driveGb is { } dg2 && dg2 > 0 ? Nv(1 - (freeGb ?? 0) / dg2) : Sv("-");
            double maxGb = 0.01; foreach (var fr in fileList.Take(6)) if (fr.Count > 1 && fr[1] is double g0 && g0 > maxGb) maxGb = g0;
            for (int k = 0; k < 6; k++)
            {
                int row = 23 + k;
                if (k < fileList.Count && fileList[k].Count > 2)
                {
                    var fr = fileList[k]; double gb = fr[1] is double g1 ? g1 : 0;
                    cache["B" + row] = Sv(fr[0]?.ToString() ?? ""); cache["M" + row] = Nv(gb);
                    cache["O" + row] = Sv(new string('\u2588', (int)Math.Round(gb / maxGb * 22))); cache["S" + row] = Sv(fr[2]?.ToString() ?? "");
                }
                else { cache["B" + row] = Sv(""); cache["M" + row] = Sv(""); cache["O" + row] = Sv(""); cache["S" + row] = Sv(""); }
            }
            sheet1 = Regex.Replace(sheet1, "<c r=\"([A-Z]+\\d+)\" s=\"(\\d+)\"><f>(.*?)</f><v></v></c>", m =>
            {
                if (!cache.TryGetValue(m.Groups[1].Value, out var cv)) return m.Value;
                var at = $"<c r=\"{m.Groups[1].Value}\" s=\"{m.Groups[2].Value}\"";
                return cv.N is { } nv ? at + $"><f>{m.Groups[3].Value}</f><v>{nv.ToString(CultureInfo.InvariantCulture)}</v></c>"
                                      : at + $" t=\"str\"><f>{m.Groups[3].Value}</f><v>{E(cv.S ?? "")}</v></c>";
            }, RegexOptions.Singleline);
            // nothing over 50 MB: say so in the first line instead of leaving the box empty (a plain text cell, no formula)
            if (fileList.Count == 0)
                sheet1 = Regex.Replace(sheet1, "<c r=\"B23\" s=\"(\\d+)\" t=\"str\"><f>.*?</f><v></v></c>", m => $"<c r=\"B23\" s=\"{m.Groups[1].Value}\" t=\"inlineStr\"><is><t>No file bigger than 50 MB was found in this scan.</t></is></c>", RegexOptions.Singleline);
            Text("xl/worksheets/sheet1.xml", sheet1);
            if (logo != null) Put("xl/media/image1.png", logo);

            // data sheets: keep header rows, take the cell styles from template rows 4 (header) and 5 (data)
            void Table(string name, IEnumerable<IEnumerable<object?>> rows)
            {
                var xml = Read(name);
                var keep = string.Concat(Regex.Matches(xml, "<row r=\"[1-4]\"[^>]*?(/>|>.*?</row>)", RegexOptions.Singleline).Select(m => m.Value));
                var sb = new StringBuilder("<sheetData>" + keep);
                int rn = 5;
                foreach (var row in rows)
                {
                    sb.Append($"<row r=\"{rn}\">");
                    int c = 0;
                    foreach (var v in row)
                    {
                        var col = (char)('B' + c++);
                        var style = Regex.Match(xml, $"r=\"{col}5\" s=\"(\\d+)\"").Groups[1].Value;
                        var at = $"<c r=\"{col}{rn}\" s=\"{(style == "" ? "0" : style)}\"";
                        if (v is double or int or long) sb.Append(at + $"><v>{Convert.ToString(v, CultureInfo.InvariantCulture)}</v></c>");
                        else sb.Append(at + $" t=\"inlineStr\"><is><t>{E(v?.ToString() ?? "")}</t></is></c>");
                    }
                    sb.Append("</row>");
                    rn++;
                }
                sb.Append("</sheetData>");
                Text(name, Regex.Replace(xml, "<sheetData>.*</sheetData>", _ => sb.ToString(), RegexOptions.Singleline));
            }
            Table("xl/worksheets/sheet2.xml", folders);
            Table("xl/worksheets/sheet3.xml", files);

            // hidden ChartData sheet: A2:B7 = biggest folders, B9 drive, B10 free, B11 found
            var cd = new StringBuilder("<sheetData>");
            string Str(string cell, string v) => $"<c r=\"{cell}\" t=\"inlineStr\"><is><t>{E(v)}</t></is></c>";
            string Num(string cell, double? v) => v is { } d ? $"<c r=\"{cell}\"><v>{d.ToString(CultureInfo.InvariantCulture)}</v></c>" : "";
            cd.Append("<row r=\"1\">" + Str("A1", "Folder") + Str("B1", "GB") + "</row>");
            int n = 2;
            foreach (var (name, gb) in top.Take(6)) { cd.Append($"<row r=\"{n}\">" + Str($"A{n}", name) + Num($"B{n}", gb) + "</row>"); n++; }
            cd.Append("<row r=\"9\">" + Num("B9", driveGb) + "</row><row r=\"10\">" + Num("B10", freeGb) + "</row><row r=\"11\">" + Num("B11", foundGb) + "</row></sheetData>");
            Text("xl/worksheets/sheet4.xml", Regex.Replace(Read("xl/worksheets/sheet4.xml"), "<sheetData>.*</sheetData>", _ => cd.ToString(), RegexOptions.Singleline));
        }
        File.WriteAllBytes(path, ms.ToArray());
    }

    static readonly string Data = string.Concat(
        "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");
}
