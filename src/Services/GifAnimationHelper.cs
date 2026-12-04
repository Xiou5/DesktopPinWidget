using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopPinWidget.Services
{
    public class GifAnimationData
    {
        public List<BitmapSource> Frames { get; private set; }
        public List<int> DelaysMs { get; private set; }
        public int PixelWidth { get; private set; }
        public int PixelHeight { get; private set; }

        private const int PropertyTagFrameDelay = 0x5100;
        private const int MaxGifDimension = 960;
        private const int MaxGifFrameCount = 360;

        private GifAnimationData()
        {
            Frames = new List<BitmapSource>();
            DelaysMs = new List<int>();
        }

        public static GifAnimationData TryLoad(string filePath)
        {
            try
            {
                byte[] bytes;
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    // Guard against accidentally loading multi-hundred-MB files into memory
                    if (fs.Length <= 0 || fs.Length > 80 * 1024 * 1024)
                    {
                        return null;
                    }
                    bytes = new byte[fs.Length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = fs.Read(bytes, offset, bytes.Length - offset);
                        if (read <= 0) break;
                        offset += read;
                    }
                }

                using (MemoryStream ms = new MemoryStream(bytes))
                using (Image img = Image.FromStream(ms, true, false))
                {
                    FrameDimension dim = new FrameDimension(img.FrameDimensionsList[0]);
                    int totalFrames = img.GetFrameCount(dim);
                    if (totalFrames <= 1)
                    {
                        return null;
                    }

                    byte[] delayBytes = null;
                    try
                    {
                        PropertyItem prop = img.GetPropertyItem(PropertyTagFrameDelay);
                        if (prop != null && prop.Value != null)
                        {
                            delayBytes = prop.Value;
                        }
                    }
                    catch
                    {
                        delayBytes = null;
                    }

                    int targetW = img.Width;
                    int targetH = img.Height;
                    if (targetW > MaxGifDimension || targetH > MaxGifDimension)
                    {
                        double scale = Math.Min((double)MaxGifDimension / targetW, (double)MaxGifDimension / targetH);
                        targetW = Math.Max(1, (int)Math.Round(targetW * scale));
                        targetH = Math.Max(1, (int)Math.Round(targetH * scale));
                    }

                    int step = totalFrames > MaxGifFrameCount ? (int)Math.Ceiling((double)totalFrames / MaxGifFrameCount) : 1;

                    GifAnimationData data = new GifAnimationData
                    {
                        PixelWidth = img.Width,
                        PixelHeight = img.Height
                    };

                    // Reuse a single compositing buffer across all frames to minimize GC & GDI+ churn
                    using (Bitmap frameBmp = new Bitmap(targetW, targetH, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    using (Graphics g = Graphics.FromImage(frameBmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.CompositingMode = CompositingMode.SourceCopy;

                        for (int i = 0; i < totalFrames; i += step)
                        {
                            img.SelectActiveFrame(dim, i);

                            int delayMs = 0;
                            for (int s = 0; s < step && (i + s) < totalFrames; s++)
                            {
                                int idx = i + s;
                                int frameDelay = 100;
                                if (delayBytes != null && (idx * 4 + 3) < delayBytes.Length)
                                {
                                    int centiseconds = BitConverter.ToInt32(delayBytes, idx * 4);
                                    frameDelay = centiseconds * 10;
                                    if (frameDelay < 20) frameDelay = 100;
                                }
                                delayMs += frameDelay;
                            }

                            g.CompositingMode = CompositingMode.SourceCopy;
                            g.Clear(System.Drawing.Color.Transparent);
                            g.CompositingMode = CompositingMode.SourceOver;
                            g.DrawImage(img, 0, 0, targetW, targetH);

                            BitmapSource source = ConvertBitmapToBitmapSource(frameBmp);
                            data.Frames.Add(source);
                            data.DelaysMs.Add(delayMs);
                        }
                    }

                    return data.Frames.Count > 1 ? data : null;
                }
            }
            catch
            {
                return null;
            }
        }

        private static BitmapSource ConvertBitmapToBitmapSource(Bitmap bitmap)
        {
            Rectangle rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            BitmapData bmpData = bitmap.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                int bufferSize = Math.Abs(bmpData.Stride) * bitmap.Height;
                BitmapSource src = BitmapSource.Create(
                    bitmap.Width,
                    bitmap.Height,
                    96.0,
                    96.0,
                    PixelFormats.Bgra32,
                    null,
                    bmpData.Scan0,
                    bufferSize,
                    bmpData.Stride);
                src.Freeze();
                return src;
            }
            finally
            {
                bitmap.UnlockBits(bmpData);
            }
        }
    }
}
