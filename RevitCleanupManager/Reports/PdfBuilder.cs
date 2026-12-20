using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace RevitCleanupManager.Reports
{
    /// <summary>
    /// Tiny dependency-free PDF writer (A4 landscape, built-in Helvetica). Supports text,
    /// rectangles, wrapped tables with automatic page breaks and "Page x of y" footers.
    /// </summary>
    internal sealed class PdfBuilder
    {
        public const float PageW = 842f, PageH = 595f, Margin = 36f;
        public static float ContentW => PageW - 2 * Margin;

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private readonly List<StringBuilder> _pages = new();
        private StringBuilder _c = new();
        public float Y;
        public string FooterLeft = "";

        // Helvetica advance widths for ASCII 32..126 (1/1000 em)
        private static readonly short[] Wd =
        {
            278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,
            556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,
            1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,
            667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,
            333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,
            556,556,333,500,278,556,500,722,500,500,500,334,260,334,584
        };

        public void NewPage()
        {
            _c = new StringBuilder();
            _pages.Add(_c);
            Y = PageH - Margin;
        }

        // ---------------------------------------------------------- text metrics
        public static string Clean(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s!.Length);
            foreach (char ch in s)
            {
                if (ch == '\u2026') sb.Append("...");
                else if (ch == '\u2013' || ch == '\u2014') sb.Append('-');
                else if (ch == '\u2018' || ch == '\u2019') sb.Append('\'');
                else if (ch == '\u201C' || ch == '\u201D') sb.Append('"');
                else if (ch == '\t') sb.Append(' ');
                else if (ch == '\n') sb.Append('\n');
                else if (ch < 32) { }
                else if (ch > 255) sb.Append('?');
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        public static float Width(string s, float size, bool bold)
        {
            float w = 0;
            foreach (char ch in s) w += (ch >= 32 && ch <= 126 ? Wd[ch - 32] : 556);
            return w / 1000f * size * (bold ? 1.07f : 1f);
        }

        public static List<string> Wrap(string text, float width, float size, bool bold)
        {
            var lines = new List<string>();
            foreach (var para in Clean(text).Replace("\r", "").Split(new[] { '\n' }))
            {
                var cur = new StringBuilder();
                foreach (var word in para.Split(new[] { ' ' }))
                {
                    string w2 = word;
                    while (Width(w2, size, bold) > width && w2.Length > 1)
                    {
                        int n = 1;
                        while (n < w2.Length - 1 && Width(w2.Substring(0, n + 1), size, bold) <= width) n++;
                        if (cur.Length > 0) { lines.Add(cur.ToString()); cur.Clear(); }
                        lines.Add(w2.Substring(0, n));
                        w2 = w2.Substring(n);
                    }
                    string trial = cur.Length == 0 ? w2 : cur + " " + w2;
                    if (cur.Length == 0 || Width(trial, size, bold) <= width) { cur.Clear(); cur.Append(trial); }
                    else { lines.Add(cur.ToString()); cur.Clear(); cur.Append(w2); }
                }
                lines.Add(cur.ToString());
            }
            return lines;
        }

        // ---------------------------------------------------------- drawing
        private static string F(float v) => v.ToString("0.##", Inv);
        private static string Col(int hex) =>
            string.Format(Inv, "{0:0.###} {1:0.###} {2:0.###}", ((hex >> 16) & 255) / 255.0, ((hex >> 8) & 255) / 255.0, (hex & 255) / 255.0);

        private static string Esc(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

        public void Rect(float x, float y, float w, float h, int fill)
            => _c.Append(Col(fill)).Append(" rg ").Append(F(x)).Append(' ').Append(F(y)).Append(' ').Append(F(w)).Append(' ').Append(F(h)).Append(" re f\n");

        public void HLine(float x1, float x2, float y, int color, float width = 0.5f)
            => _c.Append(Col(color)).Append(" RG ").Append(F(width)).Append(" w ").Append(F(x1)).Append(' ').Append(F(y)).Append(" m ")
                 .Append(F(x2)).Append(' ').Append(F(y)).Append(" l S\n");

        public void Text(float x, float baseline, string text, float size, bool bold, int color)
        {
            string t = Clean(text).Replace("\n", " ");
            if (t.Length == 0) return;
            _c.Append("BT ").Append(Col(color)).Append(" rg /").Append(bold ? "F2" : "F1").Append(' ').Append(F(size)).Append(" Tf 1 0 0 1 ")
              .Append(F(x)).Append(' ').Append(F(baseline)).Append(" Tm (").Append(Esc(t)).Append(") Tj ET\n");
        }

        public void TextRight(float xRight, float baseline, string text, float size, bool bold, int color)
            => Text(xRight - Width(Clean(text), size, bold), baseline, text, size, bold, color);

        public void Heading(string text, float size = 13f)
        {
            if (Y - size - 40 < Margin + 20) NewPage();
            Y -= 10;
            Text(Margin, Y - size, text, size, true, 0x1F3A5F);
            Y -= size + 4;
            HLine(Margin, PageW - Margin, Y, 0x1F3A5F, 1f);
            Y -= 8;
        }

        public void Paragraph(string text, float size = 9f, bool bold = false, int color = 0x333333)
        {
            foreach (var line in Wrap(text, ContentW, size, bold))
            {
                if (Y - size - 2 < Margin + 20) NewPage();
                Text(Margin, Y - size, line, size, bold, color);
                Y -= size + 3;
            }
        }

        /// <summary>Draws a table with wrapped cells. If statusCol >= 0, PASS/FAIL/SKIPPED cells are coloured.</summary>
        public void Table(float[] rel, string[] heads, List<string[]> rows, int statusCol = -1, float fs = 8.5f)
        {
            float tot = rel.Sum();
            var w = rel.Select(r => r / tot * ContentW).ToArray();
            const float pad = 3.5f;
            float lh = fs + 2.5f;

            void DrawHead()
            {
                float h = lh + 2 * pad;
                if (Y - h < Margin + 20) NewPage();
                Rect(Margin, Y - h, ContentW, h, 0x1F3A5F);
                float x = Margin;
                for (int i = 0; i < heads.Length; i++) { Text(x + pad, Y - pad - fs, heads[i], fs, true, 0xFFFFFF); x += w[i]; }
                Y -= h;
            }

            DrawHead();
            int ri = 0;
            foreach (var row in rows)
            {
                var wrapped = new List<string>[w.Length];
                int maxLines = 1;
                for (int i = 0; i < w.Length; i++)
                {
                    wrapped[i] = Wrap(i < row.Length ? row[i] : "", w[i] - 2 * pad, fs, false);
                    if (wrapped[i].Count > 10) { wrapped[i] = wrapped[i].Take(10).ToList(); wrapped[i][9] += "..."; }
                    maxLines = Math.Max(maxLines, wrapped[i].Count);
                }
                float h = maxLines * lh + 2 * pad;
                if (Y - h < Margin + 20) { NewPage(); DrawHead(); }

                if (ri % 2 == 1) Rect(Margin, Y - h, ContentW, h, 0xF3F5F8);
                float x = Margin;
                for (int i = 0; i < w.Length; i++)
                {
                    bool status = i == statusCol && row.Length > i;
                    if (status)
                    {
                        string v = row[i];
                        int fill = v == "PASS" ? 0x2E7D32 : v == "FAIL" ? 0xB3261E : 0x6B7785;
                        Rect(x + 2, Y - h + 2, w[i] - 4, h - 4, fill);
                        Text(x + pad + 1, Y - pad - fs, v, fs, true, 0xFFFFFF);
                    }
                    else
                    {
                        float yy = Y - pad - fs;
                        foreach (var line in wrapped[i]) { Text(x + pad, yy, line, fs, false, 0x222222); yy -= lh; }
                    }
                    x += w[i];
                }
                HLine(Margin, PageW - Margin, Y - h, 0xD5DAE0);
                Y -= h;
                ri++;
            }
            Y -= 6;
        }

        // ---------------------------------------------------------- output
        public byte[] Build()
        {
            int n = _pages.Count;
            for (int i = 0; i < n; i++)
            {
                var sb = _pages[i];
                var old = _c; _c = sb;
                HLine(Margin, PageW - Margin, Margin - 8, 0xBFC5CC);
                Text(Margin, Margin - 20, FooterLeft, 8, false, 0x6B7785);
                TextRight(PageW - Margin, Margin - 20, $"Page {i + 1} of {n}", 8, false, 0x6B7785);
                _c = old;
            }

            var ms = new MemoryStream();
            var offsets = new List<long>();
            void Raw(string s) { var b = Encoding.ASCII.GetBytes(s); ms.Write(b, 0, b.Length); }
            void Obj(string body) { offsets.Add(ms.Position); Raw((offsets.Count) + " 0 obj\n" + body + "\nendobj\n"); }

            Raw("%PDF-1.4\n");
            ms.Write(new byte[] { 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A }, 0, 6);

            var kids = string.Join(" ", Enumerable.Range(0, n).Select(i => (5 + 2 * i) + " 0 R"));
            Obj("<< /Type /Catalog /Pages 2 0 R >>");
            Obj($"<< /Type /Pages /Kids [{kids}] /Count {n} >>");
            Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
            Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");

            for (int i = 0; i < n; i++)
            {
                int contentObj = 6 + 2 * i;
                Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {F(PageW)} {F(PageH)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentObj} 0 R >>");

                string content = _pages[i].ToString();
                var bytes = new byte[content.Length];
                for (int k = 0; k < content.Length; k++) bytes[k] = content[k] > 255 ? (byte)'?' : (byte)content[k];

                offsets.Add(ms.Position);
                Raw($"{offsets.Count} 0 obj\n<< /Length {bytes.Length} >>\nstream\n");
                ms.Write(bytes, 0, bytes.Length);
                Raw("\nendstream\nendobj\n");
            }

            long xref = ms.Position;
            Raw($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
            foreach (var o in offsets) Raw(o.ToString("0000000000", Inv) + " 00000 n \n");
            Raw($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return ms.ToArray();
        }
    }
}
