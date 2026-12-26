using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;

namespace WindowsCleaner
{
    /// <summary>Standbild des eigenen Fensterinhalts samt Mica-Hintergrund (für den Wechsel hell/dunkel).</summary>
    internal static class WindowSnapshot
    {
        public static WriteableBitmap? Capture(IntPtr hwnd)
        {
            if (!GetWindowRect(hwnd, out RECT window) || !GetClientRect(hwnd, out RECT client)) return null;
            var origin = new POINT();
            if (!ClientToScreen(hwnd, ref origin)) return null;
            // Der Inhalt beginnt nicht an der Fensterkante, sondern dort, wo WinUI seine Zeichenfläche hingelegt hat.
            IntPtr content = FindWindowEx(hwnd, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
            if (content != IntPtr.Zero && GetWindowRect(content, out RECT area))
            {
                origin = new POINT { x = area.left, y = area.top };
                client = new RECT { right = area.right - area.left, bottom = area.bottom - area.top };
            }
            int width = window.right - window.left, height = window.bottom - window.top;
            int clientWidth = client.right, clientHeight = client.bottom;
            int left = origin.x - window.left, top = origin.y - window.top;
            if (clientWidth <= 0 || clientHeight <= 0 || left < 0 || top < 0 || left + clientWidth > width || top + clientHeight > height) return null;

            IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), bitmap = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                var info = new BITMAPINFOHEADER { biSize = 40, biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
                bitmap = CreateDIBSection(dc, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
                if (bitmap == IntPtr.Zero) return null;
                old = SelectObject(dc, bitmap);
                if (!PrintWindow(hwnd, dc, PW_RENDERFULLCONTENT)) return null;
                GdiFlush();

                var pixels = new byte[clientWidth * clientHeight * 4];
                for (int y = 0; y < clientHeight; y++)
                    Marshal.Copy(bits + ((y + top) * width + left) * 4, pixels, y * clientWidth * 4, clientWidth * 4);
                for (int i = 3; i < pixels.Length; i += 4)
                    pixels[i] = 255;

                var image = new WriteableBitmap(clientWidth, clientHeight);
                pixels.CopyTo(image.PixelBuffer);
                image.Invalidate();
                return image;
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(dc, old);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                DeleteDC(dc);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        private const uint PW_RENDERFULLCONTENT = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x, y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    }
}
