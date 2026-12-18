using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace NoCensor;

internal static class ImageFx
{
    /// <summary>A copy of the image darkened by the given alpha of black (the "outside the selection" look).</summary>
    public static Bitmap Dim(Bitmap src, int alpha)
    {
        var bmp = new Bitmap(src);
        using var g = Graphics.FromImage(bmp);
        using var b = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0));
        g.FillRectangle(b, 0, 0, bmp.Width, bmp.Height);
        return bmp;
    }

    /// <summary>
    /// Heavy blur of the whole image: downscale, three box-blur passes, smooth upscale.
    /// Strong enough that text under it is not readable.
    /// </summary>
    public static Bitmap Blur(Bitmap src, int factor = 4, int radius = 5, int passes = 3)
    {
        int w = Math.Max(1, src.Width / factor);
        int h = Math.Max(1, src.Height / factor);
        using var small = Resize(src, w, h, InterpolationMode.HighQualityBilinear);
        for (int i = 0; i < passes; i++) BoxBlur(small, radius);
        return Resize(small, src.Width, src.Height, InterpolationMode.HighQualityBicubic);
    }

    /// <summary>Mosaic of the whole image with square blocks of the given size.</summary>
    public static Bitmap Pixelate(Bitmap src, int block = 14)
    {
        int w = Math.Max(1, (src.Width + block - 1) / block);
        int h = Math.Max(1, (src.Height + block - 1) / block);
        using var small = Resize(src, w, h, InterpolationMode.HighQualityBilinear);
        var big = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(big);
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(small, new Rectangle(0, 0, w * block, h * block), 0, 0, w, h, GraphicsUnit.Pixel);
        return big;
    }

    private static Bitmap Resize(Bitmap src, int w, int h, InterpolationMode mode)
    {
        var dst = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(dst);
        g.InterpolationMode = mode;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingMode = CompositingMode.SourceCopy;
        using var attr = new ImageAttributes();
        attr.SetWrapMode(WrapMode.TileFlipXY); // no dark fringe at the edges
        g.DrawImage(src, new Rectangle(0, 0, w, h), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attr);
        return dst;
    }

    /// <summary>In-place separable box blur (sliding window, edges clamped).</summary>
    private static void BoxBlur(Bitmap bmp, int r)
    {
        int w = bmp.Width, h = bmp.Height;
        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int stride = data.Stride / 4;
            var px = new int[stride * h];
            Marshal.Copy(data.Scan0, px, 0, px.Length);
            var tmp = new int[px.Length];

            Pass(px, tmp, w, h, stride, r, horizontal: true);
            Pass(tmp, px, w, h, stride, r, horizontal: false);

            Marshal.Copy(px, 0, data.Scan0, px.Length);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static void Pass(int[] src, int[] dst, int w, int h, int stride, int r, bool horizontal)
    {
        int lines = horizontal ? h : w;
        int len = horizontal ? w : h;
        int div = r * 2 + 1;

        Parallel.For(0, lines, line =>
        {
            int Index(int i)
            {
                i = i < 0 ? 0 : (i >= len ? len - 1 : i);
                return horizontal ? line * stride + i : i * stride + line;
            }

            int sa = 0, sr = 0, sg = 0, sb = 0;
            for (int i = -r; i <= r; i++)
            {
                int c = src[Index(i)];
                sa += (c >> 24) & 255; sr += (c >> 16) & 255; sg += (c >> 8) & 255; sb += c & 255;
            }

            for (int i = 0; i < len; i++)
            {
                dst[Index(i)] = ((sa / div) << 24) | ((sr / div) << 16) | ((sg / div) << 8) | (sb / div);
                int cOut = src[Index(i - r)];
                int cIn = src[Index(i + r + 1)];
                sa += ((cIn >> 24) & 255) - ((cOut >> 24) & 255);
                sr += ((cIn >> 16) & 255) - ((cOut >> 16) & 255);
                sg += ((cIn >> 8) & 255) - ((cOut >> 8) & 255);
                sb += (cIn & 255) - (cOut & 255);
            }
        });
    }
}
