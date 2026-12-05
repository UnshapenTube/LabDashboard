// Small drawing helpers for LabDashboard's own screens (Netdata page, zoom, calibration, overlays).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;

namespace ShaferWare.LabDashboard
{
    internal static class Gfx
    {
        [ThreadStatic] private static Dictionary<string, Font> _fonts;
        [ThreadStatic] private static Dictionary<Color, SolidBrush> _brushes;
        private const string FontName = "Segoe UI";

        public static Font Font(float px, bool bold)
        {
            if (_fonts == null) _fonts = new Dictionary<string, Font>();
            string key = px.ToString(CultureInfo.InvariantCulture) + (bold ? "b" : "r");
            Font f;
            if (!_fonts.TryGetValue(key, out f))
            {
                f = new Font(FontName, px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                _fonts[key] = f;
            }
            return f;
        }

        public static SolidBrush Brush(Color c)
        {
            if (_brushes == null) _brushes = new Dictionary<Color, SolidBrush>();
            SolidBrush b;
            if (!_brushes.TryGetValue(c, out b)) { b = new SolidBrush(c); _brushes[c] = b; }
            return b;
        }

        private static StringFormat Fmt(StringAlignment align)
        {
            var sf = new StringFormat(StringFormat.GenericTypographic);
            sf.Alignment = align;
            sf.LineAlignment = StringAlignment.Center;
            sf.FormatFlags = (sf.FormatFlags & ~StringFormatFlags.LineLimit) | StringFormatFlags.NoWrap | StringFormatFlags.NoClip | StringFormatFlags.MeasureTrailingSpaces;
            return sf;
        }

        public static void Text(Graphics g, float x, float y, float w, float h, string s, float px, Color c,
                                StringAlignment align = StringAlignment.Near, bool bold = false)
        {
            if (string.IsNullOrEmpty(s)) return;
            using (var sf = Fmt(align)) g.DrawString(s, Font(px, bold), Brush(c), new RectangleF(x, y, w, h), sf);
        }

        public static float Measure(Graphics g, string s, float px, bool bold)
        {
            using (var sf = Fmt(StringAlignment.Near)) return g.MeasureString(s, Font(px, bold), int.MaxValue, sf).Width;
        }

        public static void FitText(Graphics g, float x, float y, float w, float h, string s, float px, Color c,
                                   StringAlignment align, bool bold, float minPx = 10)
        {
            if (string.IsNullOrEmpty(s)) return;
            while (px > minPx && Measure(g, s, px, bold) > w) px -= 1;
            if (Measure(g, s, px, bold) > w)
            {
                while (s.Length > 2 && Measure(g, s + "…", px, bold) > w) s = s.Substring(0, s.Length - 1);
                s = s.TrimEnd() + "…";
            }
            Text(g, x, y, w, h, s, px, c, align, bold);
        }

        public static void Rect(Graphics g, float x, float y, float w, float h, Color c) { g.FillRectangle(Brush(c), x, y, w, h); }

        public static GraphicsPath Rounded(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            float d = r * 2;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Status pill right-aligned at pillRight (same look as DNS Monitor's).</summary>
        public static void Pill(Graphics g, float pillRight, float y, float leftLimit, string text, Color fill, Color textColor)
        {
            float maxW = pillRight - leftLimit;
            float px = 14;
            while (px > 10 && Measure(g, text, px, true) + 24 > maxW) px -= 1;
            float pw = Math.Min(maxW, Measure(g, text, px, true) + 24);
            float x = pillRight - pw;
            using (var path = Rounded(x, y, pw, 24, 12)) g.FillPath(Brush(fill), path);
            FitText(g, x + 10, y, pw - 20, 24, text, px, textColor, StringAlignment.Center, true, 9);
        }

        /// <summary>Thin line chart.</summary>
        public static void Spark(Graphics g, RectangleF r, double[] v, double min, Color c, bool fill)
        {
            if (v == null || v.Length < 2) return;
            double max = v.Max(), lo = double.IsNaN(min) ? v.Min() : Math.Min(min, v.Min());
            if (double.IsNaN(min) && max - lo < 5) { double mid = (max + lo) / 2; lo = mid - 2.5; max = mid + 2.5; }
            if (max - lo < 1e-9) max = lo + 1;
            var pts = new PointF[v.Length];
            for (int i = 0; i < v.Length; i++)
                pts[i] = new PointF(r.X + r.Width * i / (v.Length - 1), (float)(r.Bottom - r.Height * (v[i] - lo) / (max - lo)));
            using (var p = new Pen(c, 2f) { LineJoin = LineJoin.Round }) g.DrawLines(p, pts);
        }

        /// <summary>Filled area chart; down = grows downward from the top edge (for mirrored in/out charts).</summary>
        public static void Area(Graphics g, RectangleF r, double[] v, double max, Color c, bool down)
        {
            if (v == null || v.Length < 2 || max <= 0) return;
            var pts = new List<PointF>();
            float baseY = down ? r.Y : r.Bottom;
            pts.Add(new PointF(r.X, baseY));
            for (int i = 0; i < v.Length; i++)
            {
                float h = (float)(r.Height * Math.Max(0, Math.Min(1, v[i] / max)));
                pts.Add(new PointF(r.X + r.Width * i / (v.Length - 1), down ? r.Y + h : r.Bottom - h));
            }
            pts.Add(new PointF(r.Right, baseY));
            using (var b = new SolidBrush(Color.FromArgb(70, c))) g.FillPolygon(b, pts.ToArray());
            using (var p = new Pen(c, 2f) { LineJoin = LineJoin.Round }) g.DrawLines(p, pts.Skip(1).Take(pts.Count - 2).ToArray());
        }
    }
}
