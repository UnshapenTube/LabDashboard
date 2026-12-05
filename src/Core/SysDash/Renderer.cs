// Draws a layout to an 800x480 bitmap (scaled for other screen sizes).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace ShaferWare.SysDash
{
    internal static class Renderer
    {
        // GDI+ objects are not thread-safe: the screen worker and the editor each get their own cache.
        [ThreadStatic] private static Dictionary<string, Font> _fonts;
        [ThreadStatic] private static Dictionary<Color, SolidBrush> _brushes;

        private static Font F(float px, bool bold)
        {
            if (_fonts == null) _fonts = new Dictionary<string, Font>();
            string key = px.ToString(CultureInfo.InvariantCulture) + (bold ? "b" : "r");
            Font f;
            if (!_fonts.TryGetValue(key, out f))
            {
                f = new Font("Segoe UI", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                _fonts[key] = f;
            }
            return f;
        }

        private static SolidBrush B(Color c)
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

        private static void Text(Graphics g, float x, float y, float w, float h, string s, float px, Color c,
                                 StringAlignment align = StringAlignment.Near, bool bold = false)
        {
            if (string.IsNullOrEmpty(s)) return;
            using (var sf = Fmt(align)) g.DrawString(s, F(px, bold), B(c), new RectangleF(x, y, w, h), sf);
        }

        /// <summary>Draws text, shrinking the font until it fits the width.</summary>
        private static void FitText(Graphics g, float x, float y, float w, float h, string s, float px, Color c,
                                    StringAlignment align, bool bold, float minPx = 10)
        {
            if (string.IsNullOrEmpty(s)) return;
            using (var sf = Fmt(align))
            {
                while (px > minPx && g.MeasureString(s, F(px, bold), int.MaxValue, sf).Width > w) px -= 1;
                g.DrawString(s, F(px, bold), B(c), new RectangleF(x, y, w, h), sf);
            }
        }

        private static void Rect(Graphics g, float x, float y, float w, float h, Color c) { g.FillRectangle(B(c), x, y, w, h); }

        private static void Bar(Graphics g, float x, float y, float w, float h, float? v, double max)
        {
            Rect(g, x, y, w, h, Palette.TRACK);
            if (v.HasValue && max > 0)
            {
                double frac = Math.Max(0, Math.Min(1, v.Value / max));
                if (frac > 0) Rect(g, x, y, (float)(w * frac), h, Palette.BARC);
            }
        }

        private static string ShortName(string full)
        {
            if (string.IsNullOrEmpty(full)) return "";
            var s = full.Replace("NVIDIA GeForce ", "").Replace("AMD Radeon ", "RADEON ").Replace("Intel(R) ", "")
                        .Replace("Core(TM) ", "").Replace("AMD ", "").Replace(" Processor", "");
            return s.ToUpperInvariant();
        }

        private static string LabelFor(Slot slot, MetricDef d)
        {
            return string.IsNullOrWhiteSpace(slot.Label) ? (d != null ? d.Label : "") : slot.Label;
        }

        public static Bitmap Render(SensorSet set, DashLayout layout, Settings cfg, DateTime now)
        {
            var bmp = new Bitmap(cfg.Width, cfg.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Palette.BG);
                if (cfg.Width != 800 || cfg.Height != 480)
                {
                    float sc = Math.Min(cfg.Width / 800f, cfg.Height / 480f);
                    g.TranslateTransform((cfg.Width - 800 * sc) / 2f, (cfg.Height - 480 * sc) / 2f);
                    g.ScaleTransform(sc, sc);
                }
                Draw(g, set ?? new SensorSet(), layout ?? new DashLayout(), cfg, now);
            }
            return bmp;
        }

        private static void Draw(Graphics g, SensorSet s, DashLayout l, Settings cfg, DateTime now)
        {
            // header
            Text(g, 16, 4, 120, 32, now.ToString("HH:mm"), 24, Palette.WHITE, StringAlignment.Near, true);
            Text(g, 140, 4, 300, 32, now.ToString("ddd, MMM d", CultureInfo.InvariantCulture), 16, Palette.LABEL);
            if (!s.Ok) Text(g, 440, 4, 344, 32, "WAITING FOR SENSORS", 14, Palette.AMBER, StringAlignment.Far, true);
            else FitText(g, 440, 4, 344, 32, l.Header, 14, Palette.LABEL, StringAlignment.Far, true);

            Panel(g, 8, l.A, s, cfg);
            Panel(g, 404, l.B, s, cfg);
            Strip(g, l.C, s, cfg);
        }

        private static void Panel(Graphics g, float x, PanelBox p, SensorSet s, Settings cfg)
        {
            const float y = 48, w = 388, h = 304;
            Rect(g, x, y, w, h, Palette.PANEL);

            var big = Metrics.Get(p.Big.Metric, s);
            string title = p.Title;
            if (string.IsNullOrWhiteSpace(title) || title.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                if (big == null) title = "";
                else if (big.Category == "CPU") title = "CPU · " + ShortName(s.CpuName);
                else if (big.Category == "GPU") title = "GPU · " + ShortName(s.GpuName);
                else if (big.Category == "Memory") title = "MEMORY";
                else title = LabelFor(p.Big, big);
            }
            FitText(g, x + 14, y + 8, 290, 22, title, 14, Palette.LABEL, StringAlignment.Near, true);

            if (big != null)
            {
                Color c = (big.Color != null ? big.Color(s, cfg) : null) ?? Palette.WHITE;
                FitText(g, x + 10, y + 30, 170, 96, big.Big(s, cfg), 80, c, StringAlignment.Far, true, 30);
                Text(g, x + 182, y + 48, 50, 40, big.Unit, big.Unit.Length > 2 ? 18 : 26, Palette.LABEL);

                // LIMIT badge when the box is about the CPU
                if (big.Category == "CPU")
                {
                    var t = s.Get("cpu.temp"); var pw = s.Get("cpu.power");
                    bool atCap = t.HasValue && t.Value >= cfg.CpuTempCap - 1;
                    bool atPpt = pw.HasValue && pw.Value >= cfg.CpuPptLimit * 0.98;
                    if (atCap || atPpt)
                    {
                        Rect(g, x + 300, y + 8, 74, 22, atCap ? Palette.RED : Palette.AMBER);
                        Text(g, x + 300, y + 8, 74, 22, "LIMIT", 13, Palette.BG, StringAlignment.Center, true);
                    }
                }
            }

            var side = Metrics.Get(p.Side.Metric, s);
            if (side != null)
            {
                FitText(g, x + 226, y + 52, 150, 18, LabelFor(p.Side, side), 12, Palette.LABEL, StringAlignment.Far, true);
                Color c = (side.Color != null ? side.Color(s, cfg) : null) ?? Palette.WHITE;
                FitText(g, x + 226, y + 70, 150, 40, side.Text(s, cfg), 26, c, StringAlignment.Far, true, 14);
            }

            float ry = y + 136;
            foreach (var slot in p.Rows)
            {
                var d = Metrics.Get(slot.Metric, s);
                if (d != null)
                {
                    FitText(g, x + 14, ry, 200, 20, LabelFor(slot, d), 13, Palette.LABEL, StringAlignment.Near, true);
                    FitText(g, x + w - 14 - 160, ry, 160, 20, d.Text(s, cfg), 15, Palette.WHITE, StringAlignment.Far, true);
                    Bar(g, x + 14, ry + 22, w - 28, 10, d.BarValue(s), d.BarMax(s, cfg));
                }
                ry += 54;
            }
        }

        private static void Strip(Graphics g, StripBox box, SensorSet s, Settings cfg)
        {
            const float sy = 360, sh = 112;
            Rect(g, 8, sy, 784, sh, Palette.PANEL);
            Text(g, 22, sy + 6, 400, 18, box.Title, 12, Palette.LABEL, StringAlignment.Near, true);

            var tiles = new List<KeyValuePair<Slot, MetricDef>>();
            foreach (var t in box.Tiles)
            {
                var d = Metrics.Get(t.Metric, s);
                if (d != null) tiles.Add(new KeyValuePair<Slot, MetricDef>(t, d));
            }
            if (tiles.Count == 0) return;
            float tw = 784f / tiles.Count;
            for (int i = 0; i < tiles.Count; i++)
            {
                float tx = 8 + i * tw;
                var slot = tiles[i].Key; var d = tiles[i].Value;
                string label = LabelFor(slot, d);
                Color c = (d.Color != null ? d.Color(s, cfg) : null) ?? Palette.WHITE;
                if (label.IndexOf("PUMP", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var v = d.Value(s);
                    if (v.HasValue && v.Value < 1500) c = Palette.RED;
                }
                if (i > 0) Rect(g, tx, sy + 34, 1, 60, Palette.TRACK);
                FitText(g, tx + 4, sy + 30, tw - 8, 18, label, 13, Palette.LABEL, StringAlignment.Center, true, 9);
                string sub = d.Sub != null ? d.Sub(s, cfg) : null;
                if (sub == null)
                    FitText(g, tx + 4, sy + 50, tw - 8, 44, d.Tile(s, cfg), 30, c, StringAlignment.Center, true, 12);
                else
                {
                    FitText(g, tx + 4, sy + 50, tw - 8, 30, d.Tile(s, cfg), 26, c, StringAlignment.Center, true, 12);
                    FitText(g, tx + 4, sy + 80, tw - 8, 20, sub, 12, Palette.LABEL, StringAlignment.Center, false, 8);
                }
            }
        }
    }
}
