// VoCore USB screen driver (libusb-1.0).

using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ShaferWare.SysDash
{
    // ------------------------------------------------------------------ VoCore screen over libusb
    internal sealed class VoCore : IDisposable
    {
        private const ushort Vid = 0xC872, Pid = 0x1004;
        private IntPtr _ctx, _dev;
        private bool _claimed;
        private byte[] _frame;

        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_init(out IntPtr ctx);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern void libusb_exit(IntPtr ctx);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern IntPtr libusb_open_device_with_vid_pid(IntPtr ctx, ushort vid, ushort pid);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern void libusb_close(IntPtr dev);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_set_configuration(IntPtr dev, int config);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_claim_interface(IntPtr dev, int iface);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_release_interface(IntPtr dev, int iface);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_control_transfer(IntPtr dev, byte reqType, byte req, ushort value, ushort index, byte[] data, ushort length, uint timeout);
        [DllImport("libusb-1.0.dll", CallingConvention = CallingConvention.StdCall)] private static extern int libusb_bulk_transfer(IntPtr dev, byte endpoint, byte[] data, int length, out int transferred, uint timeout);

        public VoCore(int brightness)
        {
            int rc = libusb_init(out _ctx);
            if (rc != 0) throw new Exception("libusb init failed (" + rc + ")");
            _dev = libusb_open_device_with_vid_pid(_ctx, Vid, Pid);
            if (_dev == IntPtr.Zero) throw new Exception("VoCore screen not found (plugged in? SimHub closed?)");
            libusb_set_configuration(_dev, 1); // may fail if already configured - harmless
            rc = libusb_claim_interface(_dev, 0);
            if (rc != 0) throw new Exception("could not claim VoCore USB interface (" + rc + ") - is SimHub or another app using it?");
            _claimed = true;
            Ctrl(new byte[] { 0x00, 0x29 }); // wake
            SetBrightness(brightness);
        }

        private void Ctrl(byte[] data)
        {
            int rc = libusb_control_transfer(_dev, 0x40, 0xB0, 0, 0, data, (ushort)data.Length, 500);
            if (rc < 0) throw new Exception("USB control transfer failed (" + rc + ")");
        }

        public void SetBrightness(int b)
        {
            Ctrl(new byte[] { 0x00, 0x51, 0x02, 0x00, 0x00, 0x00, (byte)b, 0x00 });
        }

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

        // Black frame + backlight off + display off, so the panel doesn't keep the last image
        // after the app stops (shutdown, sleep, quit).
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
            try { Ctrl(new byte[] { 0x00, 0x28 }); } catch { } // display off
        }

        public void Dispose()
        {
            try { if (_dev != IntPtr.Zero && _claimed) libusb_release_interface(_dev, 0); } catch { }
            try { if (_dev != IntPtr.Zero) libusb_close(_dev); } catch { }
            try { if (_ctx != IntPtr.Zero) libusb_exit(_ctx); } catch { }
            _dev = IntPtr.Zero; _ctx = IntPtr.Zero;
        }
    }

}
