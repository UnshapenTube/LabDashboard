// VoCore USB screen (libusb-1.0) with touch.
// Drawing is the same as SysDash / DNS Monitor. Touch comes in on interrupt endpoint 0x81 as
// 14-byte reports (same layout VoCore's own Linux driver, mpro_drm, reads):
//   [2] = contact count, then per point: xh (bits 0-3 = x high, bits 6-7 = event: 1 = lift),
//   xl, yh (bits 0-3 = y high, bits 4-7 = id), yl, weight, misc.

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace ShaferWare.LabDashboard
{
    internal sealed class VoCoreScreen : IDisposable
    {
        private const ushort Vid = 0xC872, Pid = 0x1004;
        private const byte TouchEndpoint = 0x81;
        private const int LIBUSB_ERROR_TIMEOUT = -7;
        private IntPtr _ctx, _dev;
        private bool _claimed;
        private byte[] _frame;
        private Thread _touchThread;
        private volatile bool _touchStop;

        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_init(out IntPtr ctx);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern void libusb_exit(IntPtr ctx);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern IntPtr libusb_open_device_with_vid_pid(IntPtr ctx, ushort vid, ushort pid);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern void libusb_close(IntPtr dev);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_set_configuration(IntPtr dev, int config);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_claim_interface(IntPtr dev, int iface);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_release_interface(IntPtr dev, int iface);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_control_transfer(IntPtr dev, byte reqType, byte req, ushort value, ushort index, byte[] data, ushort length, uint timeout);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_bulk_transfer(IntPtr dev, byte endpoint, byte[] data, int length, out int transferred, uint timeout);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_interrupt_transfer(IntPtr dev, byte endpoint, byte[] data, int length, out int transferred, uint timeout);

        /// <summary>Is a VoCore screen plugged in? Only looks; it doesn't claim the screen or send anything.</summary>
        public static bool IsPluggedIn()
        {
            IntPtr ctx = IntPtr.Zero;
            try
            {
                if (libusb_init(out ctx) != 0) return false;
                IntPtr dev = libusb_open_device_with_vid_pid(ctx, Vid, Pid);
                if (dev == IntPtr.Zero) return false;
                libusb_close(dev);
                return true;
            }
            catch { return false; }
            finally { if (ctx != IntPtr.Zero) try { libusb_exit(ctx); } catch { } }
        }

        public VoCoreScreen(int brightness)
        {
            int rc = libusb_init(out _ctx);
            if (rc != 0) throw new Exception("libusb init failed (" + rc + ")");
            _dev = libusb_open_device_with_vid_pid(_ctx, Vid, Pid);
            if (_dev == IntPtr.Zero) throw new Exception("VoCore screen not found (plugged in?)");
            libusb_set_configuration(_dev, 1); // may fail if already configured - harmless
            rc = libusb_claim_interface(_dev, 0);
            if (rc != 0) throw new Exception("could not claim VoCore USB interface (" + rc + ") - is SysDash, DNS Monitor or SimHub running? Only one app can drive the screen.");
            _claimed = true;
            Ctrl(new byte[] { 0x00, 0x29 }); // wake
            SetBrightness(brightness);
        }

        private void Ctrl(byte[] data)
        {
            int rc = libusb_control_transfer(_dev, 0x40, 0xB0, 0, 0, data, (ushort)data.Length, 500);
            if (rc < 0) throw new Exception("USB control transfer failed (" + rc + ")");
        }

        public void SetBrightness(int b) { Ctrl(new byte[] { 0x00, 0x51, 0x02, 0x00, 0x00, 0x00, (byte)b, 0x00 }); }

        public void Show(Bitmap bmp, bool mirror, bool rotate180)
        {
            int w = bmp.Width, h = bmp.Height;
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            int stride = data.Stride;
            var src = new byte[stride * h];
            Marshal.Copy(data.Scan0, src, 0, src.Length);
            bmp.UnlockBits(data);

            int n = w * h * 2;
            if (_frame == null || _frame.Length != n) _frame = new byte[n];
            bool flipX = mirror ^ rotate180, flipY = rotate180;
            int o = 0;
            for (int y = 0; y < h; y++)
            {
                int sy = flipY ? h - 1 - y : y;
                int row = sy * stride;
                for (int x = 0; x < w; x++)
                {
                    int sx = flipX ? w - 1 - x : x;
                    int p = row + sx * 3; // BGR
                    int b = src[p], gg = src[p + 1], r = src[p + 2];
                    int c = ((r >> 3) << 11) | ((gg >> 2) << 5) | (b >> 3);
                    _frame[o++] = (byte)(c & 0xFF);
                    _frame[o++] = (byte)(c >> 8);
                }
            }
            Ctrl(new byte[] { 0x00, 0x2C, (byte)(n & 0xFF), (byte)((n >> 8) & 0xFF), (byte)((n >> 16) & 0xFF), (byte)((n >> 24) & 0xFF) });
            int sent;
            int rc = libusb_bulk_transfer(_dev, 0x02, _frame, n, out sent, 3000);
            if (rc != 0) throw new Exception("USB frame transfer failed (" + rc + ")");
        }

        /// <summary>Starts reading touch reports. onReport(rawX, rawY, down) runs on the touch thread;
        /// onIdle() runs every ~50 ms with no report (lets the gesture code notice a missed lift).</summary>
        public void StartTouch(Action<int, int, bool> onReport, Action onIdle)
        {
            if (_touchThread != null) return;
            _touchStop = false;
            _touchThread = new Thread(() => TouchLoop(onReport, onIdle)) { IsBackground = true, Name = "VoCore touch" };
            _touchThread.Start();
        }

        private void TouchLoop(Action<int, int, bool> onReport, Action onIdle)
        {
            var buf = new byte[64];
            string lastErr = null;
            bool first = true;
            while (!_touchStop)
            {
                int got;
                int rc = libusb_interrupt_transfer(_dev, TouchEndpoint, buf, buf.Length, out got, 50);
                if (rc == 0 && got >= 7)
                {
                    int count = buf[2];
                    int x = ((buf[3] & 0x0F) << 8) | buf[4];
                    int y = ((buf[5] & 0x0F) << 8) | buf[6];
                    int ev = (buf[3] >> 6) & 0x03;
                    bool down = count > 0 && ev != 1;
                    if (first) { Log.Write("touch: first report raw=(" + x + "," + y + ") down=" + down + " bytes=" + BitConverter.ToString(buf, 0, Math.Min(got, 14))); first = false; }
                    lastErr = null;
                    try { onReport(x, y, down); } catch (Exception ex) { Log.Write("touch handler: " + ex.Message); }
                }
                else if (rc == 0 || rc == LIBUSB_ERROR_TIMEOUT)
                {
                    try { onIdle(); } catch { }
                }
                else
                {
                    string m = "touch read failed (" + rc + ")";
                    if (m != lastErr) { Log.Write(m + " - retrying"); lastErr = m; }
                    Thread.Sleep(500);
                }
            }
        }

        private void StopTouch()
        {
            if (_touchThread == null) return;
            _touchStop = true;
            _touchThread.Join(1000);
            _touchThread = null;
        }

        // Black frame + backlight off + display off, so the panel doesn't keep the last image.
        public void Blank()
        {
            try
            {
                int n = _frame != null ? _frame.Length : 800 * 480 * 2;
                var black = new byte[n];
                Ctrl(new byte[] { 0x00, 0x2C, (byte)(n & 0xFF), (byte)((n >> 8) & 0xFF), (byte)((n >> 16) & 0xFF), (byte)((n >> 24) & 0xFF) });
                int sent;
                libusb_bulk_transfer(_dev, 0x02, black, n, out sent, 1000);
            }
            catch { }
            try { SetBrightness(0); } catch { }
            try { Ctrl(new byte[] { 0x00, 0x28 }); } catch { }
        }

        public void Dispose()
        {
            StopTouch();
            try { if (_dev != IntPtr.Zero && _claimed) libusb_release_interface(_dev, 0); } catch { }
            try { if (_dev != IntPtr.Zero) libusb_close(_dev); } catch { }
            try { if (_ctx != IntPtr.Zero) libusb_exit(_ctx); } catch { }
            _dev = IntPtr.Zero; _ctx = IntPtr.Zero;
        }
    }
}
