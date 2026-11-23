using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FastRestore.UI.Smoke;

/// <summary>
/// An animated GIF of screen captures, small enough for a README: each frame keeps only the rectangle that changed,
/// its unchanged pixels transparent, with its own palette (the 255 most frequent colors of the rectangle, the others
/// mapped to the nearest). Frames are given as 32-bit BGRA pixels; each one lasts until the next one.
/// </summary>
internal sealed class GifWriter : IDisposable
{
    private const int Transparent = 255;

    private readonly Stream _stream;
    private readonly int _width;
    private readonly int _height;
    private readonly Dictionary<int, int> _binColor = new();
    private int[]? _previous;
    private (int[] Pixels, int X, int Y, int W, int H, DateTime At)? _pending;

    public GifWriter(string path, int width, int height)
    {
        _width = width;
        _height = height;
        _stream = File.Create(path);
        Write("GIF89a");
        WriteShort(width);
        WriteShort(height);
        _stream.WriteByte(0x70); // no global color table, 8 bits per channel
        _stream.WriteByte(0);
        _stream.WriteByte(0);
        // NETSCAPE2.0: loop for ever.
        _stream.Write(new byte[] { 0x21, 0xFF, 0x0B }, 0, 3);
        Write("NETSCAPE2.0");
        _stream.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 }, 0, 5);
    }

    /// <summary>Adds a frame (BGRA, <c>width * height</c>), shown from <paramref name="at"/>; an unchanged one only lengthens the last.</summary>
    public void Add(int[] pixels, DateTime at)
    {
        int x0 = _width, y0 = _height, x1 = -1, y1 = -1;
        if (_previous is null)
        {
            (x0, y0, x1, y1) = (0, 0, _width - 1, _height - 1);
        }
        else
        {
            for (int y = 0; y < _height; y++)
            {
                int row = y * _width;
                for (int x = 0; x < _width; x++)
                {
                    if (pixels[row + x] == _previous[row + x]) continue;
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                    if (y < y0) y0 = y;
                    if (y > y1) y1 = y;
                }
            }

            if (x1 < 0) return; // nothing changed: the frame shown lasts longer
        }

        Flush(at);
        _pending = (CutOut(pixels, x0, y0, x1 - x0 + 1, y1 - y0 + 1), x0, y0, x1 - x0 + 1, y1 - y0 + 1, at);
        _previous = (int[])pixels.Clone();
    }

    /// <summary>Writes the last frame, shown until <paramref name="end"/>, and closes the file.</summary>
    public void Finish(DateTime end)
    {
        Flush(end);
        _stream.WriteByte(0x3B);
        _stream.Flush();
    }

    public void Dispose() => _stream.Dispose();

    /// <summary>The changed rectangle; a pixel the previous frame already had becomes transparent (-1).</summary>
    private int[] CutOut(int[] pixels, int x, int y, int w, int h)
    {
        var cut = new int[w * h];
        for (int j = 0; j < h; j++)
        {
            for (int i = 0; i < w; i++)
            {
                int p = pixels[(y + j) * _width + x + i];
                cut[j * w + i] = _previous is not null && _previous[(y + j) * _width + x + i] == p ? -1 : p & 0xFFFFFF;
            }
        }

        return cut;
    }

    private void Flush(DateTime next)
    {
        if (_pending is not { } frame) return;
        _pending = null;
        int delay = Math.Max(2, (int)Math.Round((next - frame.At).TotalMilliseconds / 10));

        (byte[] palette, byte[] indices) = Quantize(frame.Pixels);

        // Graphic control: keep the previous frame under this one, transparent index, delay in 1/100 s.
        _stream.Write(new byte[] { 0x21, 0xF9, 0x04, 0x05 }, 0, 4);
        WriteShort(Math.Min(delay, 65535));
        _stream.WriteByte(Transparent);
        _stream.WriteByte(0);

        _stream.WriteByte(0x2C);
        WriteShort(frame.X);
        WriteShort(frame.Y);
        WriteShort(frame.W);
        WriteShort(frame.H);
        _stream.WriteByte(0x87); // local color table of 256 colors
        _stream.Write(palette, 0, palette.Length);
        Lzw(indices);
    }

    /// <summary>A palette of 255 colors and the transparent index, from the most frequent 15-bit colors.</summary>
    private (byte[] Palette, byte[] Indices) Quantize(int[] pixels)
    {
        static int Bin(int c) => ((c >> 19) & 0x1F) << 10 | ((c >> 11) & 0x1F) << 5 | ((c >> 3) & 0x1F);

        var count = new Dictionary<int, int>();
        foreach (int c in pixels)
        {
            if (c < 0) continue;
            int bin = Bin(c);
            count.TryGetValue(bin, out int n);
            count[bin] = n + 1;
            if (!_binColor.ContainsKey(bin)) _binColor[bin] = c;
        }

        // The color of a bin is the first one seen in it, for the whole GIF (not the mean of a frame's pixels): the
        // same screen color gives the same GIF color in every frame, so the pixels a frame leaves (transparent) and
        // those it redraws match, without ghosts; and the large plain areas keep their exact color.
        var colors = count.OrderByDescending(kv => kv.Value).Take(Transparent)
            .Select(kv => (Bin: kv.Key, R: (_binColor[kv.Key] >> 16) & 0xFF, G: (_binColor[kv.Key] >> 8) & 0xFF, B: _binColor[kv.Key] & 0xFF))
            .ToList();
        var palette = new byte[256 * 3];
        var index = new Dictionary<int, byte>();
        for (int i = 0; i < colors.Count; i++)
        {
            palette[i * 3] = (byte)colors[i].R;
            palette[i * 3 + 1] = (byte)colors[i].G;
            palette[i * 3 + 2] = (byte)colors[i].B;
            index[colors[i].Bin] = (byte)i;
        }

        var indices = new byte[pixels.Length];
        for (int p = 0; p < pixels.Length; p++)
        {
            int c = pixels[p];
            if (c < 0)
            {
                indices[p] = Transparent;
                continue;
            }

            int bin = Bin(c);
            if (!index.TryGetValue(bin, out byte found))
            {
                int r = (c >> 16) & 0xFF, g = (c >> 8) & 0xFF, b = c & 0xFF, best = int.MaxValue;
                for (int i = 0; i < colors.Count; i++)
                {
                    int dr = colors[i].R - r, dg = colors[i].G - g, db = colors[i].B - b, d = dr * dr * 3 + dg * dg * 4 + db * db * 2;
                    if (d >= best) continue;
                    best = d;
                    found = (byte)i;
                }

                index[bin] = found;
            }

            indices[p] = found;
        }

        return (palette, indices);
    }

    /// <summary>GIF LZW, 8-bit codes, in sub-blocks of 255 bytes.</summary>
    private void Lzw(byte[] indices)
    {
        const int minCodeSize = 8, clear = 256, end = 257;
        _stream.WriteByte(minCodeSize);
        var block = new List<byte>(255);
        int bits = 0, bitCount = 0, codeSize = minCodeSize + 1, next = end + 1;
        var table = new Dictionary<int, int>();

        void Emit(int code)
        {
            bits |= code << bitCount;
            bitCount += codeSize;
            while (bitCount >= 8)
            {
                block.Add((byte)(bits & 0xFF));
                bits >>= 8;
                bitCount -= 8;
                if (block.Count == 255) FlushBlock();
            }
        }

        void FlushBlock()
        {
            if (block.Count == 0) return;
            _stream.WriteByte((byte)block.Count);
            _stream.Write(block.ToArray(), 0, block.Count);
            block.Clear();
        }

        Emit(clear);
        int prefix = indices[0];
        for (int i = 1; i < indices.Length; i++)
        {
            int key = (prefix << 8) | indices[i];
            if (table.TryGetValue(key, out int code))
            {
                prefix = code;
                continue;
            }

            Emit(prefix);
            if (next < 4096)
            {
                table[key] = next++;
                if (next > (1 << codeSize) && codeSize < 12) codeSize++;
            }
            else
            {
                Emit(clear);
                table.Clear();
                codeSize = minCodeSize + 1;
                next = end + 1;
            }

            prefix = indices[i];
        }

        Emit(prefix);
        // The decoder adds an entry on reading that last code: the end code may need one more bit.
        if (next >= (1 << codeSize) && codeSize < 12) codeSize++;
        Emit(end);
        if (bitCount > 0) block.Add((byte)(bits & 0xFF));
        FlushBlock();
        _stream.WriteByte(0);
    }

    private void Write(string text)
    {
        foreach (char c in text) _stream.WriteByte((byte)c);
    }

    private void WriteShort(int value)
    {
        _stream.WriteByte((byte)(value & 0xFF));
        _stream.WriteByte((byte)((value >> 8) & 0xFF));
    }
}
