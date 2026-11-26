using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace FastRestore.UI.Smoke;

/// <summary>
/// <c>FastRestore.UI.Live.exe --shrink &lt;in.gif&gt; &lt;out.gif&gt; &lt;width&gt; [keep one in N]</c>: a recorded GIF made lighter for
/// the README. Scaled down to <c>width</c>; while most of the picture changes from one frame to the next (camera
/// moves, a window opening) only one frame in N is kept (3 by default), its time given to the one kept. The total
/// duration does not change.
/// </summary>
internal static partial class Program
{
    private static int Shrink(string[] args)
    {
        string input = args[0], output = args[1];
        int width = int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
        int keepOneIn = args.Length > 3 ? int.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : 3;
        using Image gif = Image.FromFile(input);
        var dimension = new FrameDimension(gif.FrameDimensionsList[0]);
        int count = gif.GetFrameCount(dimension);
        byte[] delays = gif.GetPropertyItem(0x5100)!.Value!;
        int height = (int)Math.Round(gif.Height * (double)width / gif.Width);

        using var writer = new GifWriter(output, width, height);
        using var frame = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        var pixels = new int[width * height];
        int[]? previous = null;
        DateTime at = new DateTime(2000, 1, 1);
        int skipped = 0;
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            gif.SelectActiveFrame(dimension, i);
            using (Graphics g = Graphics.FromImage(frame))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(gif, new Rectangle(0, 0, width, height));
            }

            BitmapData data = frame.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int y = 0; y < height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width, width);
            }
            finally
            {
                frame.UnlockBits(data);
            }

            for (int p = 0; p < pixels.Length; p++) pixels[p] &= 0xFFFFFF;
            // A move: the rectangle that changed covers most of the picture (a zoom leaves the flat backgrounds
            // unchanged, but the rectangle is the whole frame, and so is its cost in the GIF).
            int x0 = width, y0 = height, x1 = -1, y1 = -1;
            if (previous is not null)
            {
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0, row = y * width; x < width; x++)
                    {
                        if (pixels[row + x] == previous[row + x]) continue;
                        if (x < x0) x0 = x;
                        if (x > x1) x1 = x;
                        if (y < y0) y0 = y;
                        if (y > y1) y1 = y;
                    }
                }
            }

            bool move = x1 >= 0 && (long)(x1 - x0 + 1) * (y1 - y0 + 1) > (long)width * height / 2;
            if (move && skipped < keepOneIn - 1 && i < count - 1)
            {
                skipped++; // its time goes to the frame shown before it
            }
            else
            {
                skipped = 0;
                writer.Add(pixels, at);
                previous = (int[])pixels.Clone();
                kept++;
            }

            at = at.AddMilliseconds(BitConverter.ToInt32(delays, i * 4) * 10);
        }

        writer.Finish(at);
        Console.WriteLine($"{count} frames, {kept} kept, {(at - new DateTime(2000, 1, 1)).TotalSeconds:0} s, {new FileInfo(output).Length / 1024} KB");
        return 0;
    }
}
