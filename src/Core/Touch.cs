// Touch: raw-to-screen mapping, calibration math and gesture detection (swipe, tap, double-tap).

using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using Common = ShaferWare.Common;

namespace ShaferWare.LabDashboard
{
    internal enum GestureKind { Tap, DoubleTap, SwipeLeft, SwipeRight }

    internal sealed class Gesture
    {
        public GestureKind Kind;
        public float X, Y;           // screen pixels (after calibration)
        public float RawX, RawY;     // what the panel reported (used by calibration)
        public bool Mouse;           // a click in the floating window (never used by calibration)
        public override string ToString() { return Kind + " at " + (int)X + "," + (int)Y + " (raw " + (int)RawX + "," + (int)RawY + ")"; }
    }

    /// <summary>[touch] section of settings.ini.</summary>
    internal sealed class TouchSettings
    {
        public bool Enabled = true;
        public double[] Matrix;               // screenX = a*rx + b*ry + c ; screenY = d*rx + e*ry + f  (null = not calibrated)
        public float SwipeMinPx = 110;
        public int DoubleTapMs = 450;
        public double ZoomTimeoutSeconds = 60;
        public double ManualHoldSeconds = 60; // after a swipe, alerts don't yank the screen away for this long
        public bool Log;

        public static TouchSettings Load()
        {
            var t = new TouchSettings();
            var kv = Common.Ini.ReadSections(Path.Combine(Program.Dir, "settings.ini"));
            Func<string, string> K = k => "touch." + k;
            t.Enabled = Common.Ini.Bool(kv, K("enabled"), t.Enabled);
            t.SwipeMinPx = (float)Math.Max(40, Common.Ini.Num(kv, K("swipe_min_px"), t.SwipeMinPx));
            t.DoubleTapMs = (int)Math.Max(200, Math.Min(1000, Common.Ini.Num(kv, K("double_tap_ms"), t.DoubleTapMs)));
            t.ZoomTimeoutSeconds = Math.Max(0, Common.Ini.Num(kv, K("zoom_timeout_seconds"), t.ZoomTimeoutSeconds));
            t.ManualHoldSeconds = Math.Max(0, Common.Ini.Num(kv, K("manual_hold_seconds"), t.ManualHoldSeconds));
            t.Log = Common.Ini.Bool(kv, K("log"), t.Log);
            string m = Common.Ini.Str(kv, K("calibration"), "");
            if (m.Length > 0)
            {
                var parts = m.Split(',').Select(p => { double d; return double.TryParse(p.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : double.NaN; }).ToArray();
                if (parts.Length == 6 && parts.All(d => !double.IsNaN(d))) t.Matrix = parts;
            }
            return t;
        }

        public static string FormatMatrix(double[] m)
        {
            return string.Join(", ", m.Select(v => v.ToString("0.######", CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>Raw panel coordinates -> screen pixels.</summary>
    internal sealed class TouchMap
    {
        private readonly double[] _m;

        /// <summary>Uncalibrated: assume the panel reports pixels in its native orientation, which is
        /// the image before SysDash's mirror / rotate is applied.</summary>
        public TouchMap(TouchSettings t, LabDashboardSettings rc)
        {
            if (t.Matrix != null) { _m = t.Matrix; return; }
            bool flipX = rc.Mirror ^ rc.Rotate180, flipY = rc.Rotate180;
            _m = new double[]
            {
                flipX ? -1 : 1, 0, flipX ? rc.Width - 1 : 0,
                0, flipY ? -1 : 1, flipY ? rc.Height - 1 : 0,
            };
        }

        public void Map(float rx, float ry, out float x, out float y)
        {
            x = (float)(_m[0] * rx + _m[1] * ry + _m[2]);
            y = (float)(_m[3] * rx + _m[4] * ry + _m[5]);
        }

        /// <summary>Solves the 6 numbers from three taps (raw) on three known targets (screen).</summary>
        public static double[] Solve(float[] rx, float[] ry, float[] sx, float[] sy)
        {
            double det = rx[0] * (ry[1] - ry[2]) - ry[0] * (rx[1] - rx[2]) + (rx[1] * ry[2] - rx[2] * ry[1]);
            if (Math.Abs(det) < 1e-6) return null;
            Func<float[], double[]> solve = s =>
            {
                double a = (s[0] * (ry[1] - ry[2]) - ry[0] * (s[1] - s[2]) + (s[1] * ry[2] - s[2] * ry[1])) / det;
                double b = (rx[0] * (s[1] - s[2]) - s[0] * (rx[1] - rx[2]) + (rx[1] * s[2] - rx[2] * s[1])) / det;
                double c = (rx[0] * (ry[1] * s[2] - ry[2] * s[1]) - ry[0] * (rx[1] * s[2] - rx[2] * s[1]) + s[0] * (rx[1] * ry[2] - rx[2] * ry[1])) / det;
                return new[] { a, b, c };
            };
            var X = solve(sx); var Y = solve(sy);
            return new[] { X[0], X[1], X[2], Y[0], Y[1], Y[2] };
        }
    }

    /// <summary>Turns a stream of touch reports into gestures. Runs on the touch thread; results go to a queue.</summary>
    internal sealed class GestureRecognizer
    {
        public readonly ConcurrentQueue<Gesture> Queue = new ConcurrentQueue<Gesture>();
        public event Action GestureReady;

        private volatile TouchMap _map;
        private volatile TouchSettings _cfg;
        private bool _down;
        private float _sx, _sy, _lx, _ly, _rsx, _rsy, _rlx, _rly;   // start / last, screen and raw
        private DateTime _downAt, _lastReport;
        private DateTime _lastTapAt = DateTime.MinValue;
        private float _lastTapX, _lastTapY;

        public GestureRecognizer(TouchMap map, TouchSettings cfg) { _map = map; _cfg = cfg; }
        public void Update(TouchMap map, TouchSettings cfg) { _map = map; _cfg = cfg; }

        public void OnReport(int rawX, int rawY, bool down)
        {
            var now = DateTime.Now;
            _lastReport = now;
            if (down)
            {
                float x, y;
                _map.Map(rawX, rawY, out x, out y);
                if (!_down)
                {
                    _down = true; _downAt = now;
                    _sx = _lx = x; _sy = _ly = y; _rsx = _rlx = rawX; _rsy = _rly = rawY;
                }
                else { _lx = x; _ly = y; _rlx = rawX; _rly = rawY; }
            }
            else if (_down) Release(now);
        }

        /// <summary>No report for a while while "down": treat as lifted (some panels skip the lift report).</summary>
        public void OnIdle()
        {
            if (_down && (DateTime.Now - _lastReport).TotalMilliseconds > 180) Release(DateTime.Now);
        }

        private void Release(DateTime now)
        {
            _down = false;
            var cfg = _cfg;
            float dx = _lx - _sx, dy = _ly - _sy;
            double ms = (now - _downAt).TotalMilliseconds;
            if (Math.Abs(dx) >= cfg.SwipeMinPx && Math.Abs(dx) > 1.4f * Math.Abs(dy) && ms < 1500)
            {
                Emit(new Gesture { Kind = dx < 0 ? GestureKind.SwipeLeft : GestureKind.SwipeRight, X = _sx, Y = _sy, RawX = _rsx, RawY = _rsy });
                _lastTapAt = DateTime.MinValue;
                return;
            }
            if (Math.Abs(dx) < 40 && Math.Abs(dy) < 40 && ms < 600)
            {
                bool dbl = (now - _lastTapAt).TotalMilliseconds <= cfg.DoubleTapMs
                           && Math.Abs(_sx - _lastTapX) < 80 && Math.Abs(_sy - _lastTapY) < 80;
                // single taps always go out (calibration uses them); a double tap follows its second tap
                Emit(new Gesture { Kind = GestureKind.Tap, X = _sx, Y = _sy, RawX = _rsx, RawY = _rsy });
                if (dbl)
                {
                    Emit(new Gesture { Kind = GestureKind.DoubleTap, X = _lastTapX, Y = _lastTapY, RawX = _rsx, RawY = _rsy });
                    _lastTapAt = DateTime.MinValue;
                }
                else { _lastTapAt = now; _lastTapX = _sx; _lastTapY = _sy; }
            }
        }

        /// <summary>A gesture from the floating window's mouse (already in screen pixels).</summary>
        public void Inject(Gesture g) { Emit(g); }

        private void Emit(Gesture g)
        {
            if (_cfg.Log) Log.Write("touch: " + g);
            Queue.Enqueue(g);
            var h = GestureReady;
            if (h != null) h();
        }
    }
}
