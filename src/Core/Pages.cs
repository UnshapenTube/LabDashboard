// The screens LabDashboard can show. Each page draws itself and knows its boxes (for double-tap zoom).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using Sys = ShaferWare.SysDash;
using Common = ShaferWare.Common;

namespace ShaferWare.LabDashboard
{
    internal abstract class Page
    {
        public abstract string Key { get; }          // pc, or a Pro screen's key
        public abstract string Title { get; }        // for menus and tooltips
        public abstract Color Accent { get; }        // countdown line colour
        public double Seconds;

        /// <summary>Draws the page at any size (the renderers scale their 800x480 design).</summary>
        public abstract Bitmap Render(int width, int height, DateTime now);

        /// <summary>Boxes in 800x480 design coordinates that double-tap can zoom into.</summary>
        public abstract List<RectangleF> Regions();

        /// <summary>Worst current alert on this page (for "alert hold").</summary>
        public virtual Common.AlertLevel? Alert { get { return null; } }
        public virtual string Status { get { return ""; } }

        /// <summary>Box under a screen point (screen = 800x480 design scaled to width x height).</summary>
        public RectangleF? Hit(float x, float y, int width, int height)
        {
            float sc = Math.Min(width / 800f, height / 480f);
            float ox = (width - 800 * sc) / 2f, oy = (height - 480 * sc) / 2f;
            float dx = (x - ox) / sc, dy = (y - oy) / sc;
            var regions = Regions();
            var inside = regions.Where(r => RectangleF.Inflate(r, 4, 4).Contains(dx, dy)).OrderBy(r => r.Width * r.Height).ToList();
            if (inside.Count > 0) return inside[0];
            // in a gap between boxes: take the nearest one if it's close
            RectangleF? best = null; double bestD = 14;
            foreach (var r in regions)
            {
                double ddx = Math.Max(0, Math.Max(r.Left - dx, dx - r.Right)), ddy = Math.Max(0, Math.Max(r.Top - dy, dy - r.Bottom));
                double d = Math.Sqrt(ddx * ddx + ddy * ddy);
                if (d < bestD) { bestD = d; best = r; }
            }
            return best;
        }

        /// <summary>One box filling the screen. Renders the whole page at 2-4x so text stays sharp, then crops.</summary>
        public Bitmap RenderZoom(RectangleF region, int width, int height, DateTime now)
        {
            float sc0 = Math.Min(width / 800f, height / 480f);
            int k = (int)Math.Ceiling(Math.Min(width / region.Width, height / region.Height) / sc0);
            k = Math.Max(1, Math.Min(4, k));
            using (var big = Render(width * k, height * k, now))
            {
                float sc = Math.Min(big.Width / 800f, big.Height / 480f);
                float ox = (big.Width - 800 * sc) / 2f, oy = (big.Height - 480 * sc) / 2f;
                var src = new RectangleF(ox + region.X * sc, oy + region.Y * sc, region.Width * sc, region.Height * sc);
                var bmp = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.Clear(Common.Palette.BG);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    float margin = 6;
                    float f = Math.Min((width - 2 * margin) / src.Width, (height - 2 * margin) / src.Height);
                    float dw = src.Width * f, dh = src.Height * f;
                    var dst = new RectangleF((width - dw) / 2, (height - dh) / 2, dw, dh);
                    g.DrawImage(big, dst, src, GraphicsUnit.Pixel);
                    // hint, only where it doesn't cover the box
                    if (height - dst.Bottom >= 18)
                        Gfx.Text(g, 0, dst.Bottom + 1, width - 12, height - dst.Bottom - 2, "DOUBLE-TAP TO GO BACK", 11, Common.Palette.DIM, StringAlignment.Far, true);
                }
                return bmp;
            }
        }
    }

    internal sealed class PcPage : Page
    {
        public Sys.Settings Cfg;
        public Sys.SensorSet Set = new Sys.SensorSet { Ok = false };
        public override string Key { get { return "pc"; } }
        public override string Title { get { return "PC stats"; } }
        public override Color Accent { get { return Common.Palette.GREEN; } }

        public override Bitmap Render(int width, int height, DateTime now)
        {
            int w0 = Cfg.Width, h0 = Cfg.Height;
            Cfg.Width = width; Cfg.Height = height;
            try { return Sys.Renderer.Render(Set, Sys.Live.Active, Cfg, now); }
            finally { Cfg.Width = w0; Cfg.Height = h0; }
        }

        public override List<RectangleF> Regions()
        {
            var r = new List<RectangleF> { new RectangleF(8, 48, 388, 304), new RectangleF(404, 48, 388, 304) };
            var layout = Sys.Live.Active;
            int n = 0;
            if (layout != null && layout.C != null)
                foreach (var t in layout.C.Tiles)
                    if (Sys.Metrics.Get(t.Metric, Set) != null) n++;
            if (n == 0) r.Add(new RectangleF(8, 360, 784, 112));
            else
            {
                float tw = 784f / n;
                for (int i = 0; i < n; i++) r.Add(new RectangleF(8 + i * tw, 360, tw, 112));
            }
            return r;
        }
    }
}
