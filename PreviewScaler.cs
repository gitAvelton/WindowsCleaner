using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;

namespace WindowsCleaner
{
    /// <summary>
    /// Verkleinert Vorschaubilder mit dem Lanczos-Verfahren auf genau die angezeigte Pixelgröße.
    /// Die eingebaute Verkleinerung von WinUI lässt bei kleiner Schrift Teile von Buchstaben weg.
    /// </summary>
    internal static class PreviewScaler
    {
        /// <summary>Lädt die Datei in das Bild; width/height sind physische Pixel.</summary>
        public static async Task LoadAsync(Image image, string file, int width, int height)
        {
            try
            {
                byte[] pixels = await Task.Run(() => DecodeAsync(file, width, height));
                var bitmap = new WriteableBitmap(width, height);
                using (var target = bitmap.PixelBuffer.AsStream())
                    target.Write(pixels, 0, pixels.Length);
                bitmap.Invalidate();
                image.Source = bitmap;
            }
            catch
            {
                image.Source = new BitmapImage(new Uri(file));
            }
        }

        private static async Task<byte[]> DecodeAsync(string file, int width, int height)
        {
            using var stream = File.OpenRead(file);
            var decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            return Resize(data.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight, width, height);
        }

        private static byte[] Resize(byte[] source, int sw, int sh, int dw, int dh)
        {
            // Erst waagerecht, dann senkrecht
            var (startX, weightsX) = Weights(sw, dw);
            var rows = new float[dw * sh * 4];
            for (int y = 0; y < sh; y++)
                for (int x = 0; x < dw; x++)
                {
                    int o = (y * dw + x) * 4;
                    float[] weights = weightsX[x];
                    for (int k = 0; k < weights.Length; k++)
                    {
                        int s = (y * sw + Math.Clamp(startX[x] + k, 0, sw - 1)) * 4;
                        for (int c = 0; c < 4; c++)
                            rows[o + c] += source[s + c] * weights[k];
                    }
                }

            var (startY, weightsY) = Weights(sh, dh);
            var result = new byte[dw * dh * 4];
            for (int y = 0; y < dh; y++)
            {
                float[] weights = weightsY[y];
                for (int i = 0; i < dw * 4; i++)
                {
                    float sum = 0;
                    for (int k = 0; k < weights.Length; k++)
                        sum += rows[Math.Clamp(startY[y] + k, 0, sh - 1) * dw * 4 + i] * weights[k];
                    result[y * dw * 4 + i] = (byte)Math.Clamp(sum + 0.5f, 0, 255);
                }
            }

            // Premultiplied: Farbe darf durch das Überschwingen nicht größer als Alpha werden
            for (int i = 0; i < result.Length; i += 4)
                for (int c = 0; c < 3; c++)
                    result[i + c] = Math.Min(result[i + c], result[i + 3]);
            return result;
        }

        /// <summary>Für jeden Zielpixel: erster Quellpixel und die Gewichte (Summe 1).</summary>
        private static (int[] Start, float[][] Weights) Weights(int source, int target)
        {
            double ratio = (double)source / target, radius = 3 * ratio;
            var start = new int[target];
            var weights = new float[target][];
            for (int i = 0; i < target; i++)
            {
                double center = (i + 0.5) * ratio - 0.5;
                start[i] = (int)Math.Ceiling(center - radius);
                var w = new double[(int)Math.Floor(center + radius) - start[i] + 1];
                double sum = 0;
                for (int k = 0; k < w.Length; k++)
                    sum += w[k] = Lanczos3((start[i] + k - center) / ratio);
                weights[i] = Array.ConvertAll(w, v => (float)(v / sum));
            }
            return (start, weights);
        }

        private static double Lanczos3(double x)
        {
            if (Math.Abs(x) < 1e-9) return 1;
            if (Math.Abs(x) >= 3) return 0;
            x *= Math.PI;
            return 3 * Math.Sin(x) * Math.Sin(x / 3) / (x * x);
        }
    }
}
