using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace FastRestore.UI.Smoke;

/// <summary>
/// Records a region of the screen into an animated GIF, about 10 frames a second, with a very large mouse pointer drawn
/// on each frame (the real pointer is not in screen captures) and a yellow ring where it clicks.
/// </summary>
internal sealed class ScreenRecorder : IDisposable
{
    /// <summary>The classic arrow, 12 x 20 units.</summary>
    private static readonly PointF[] Arrow =
    {
        new(0, 0), new(0, 17), new(4, 13.5f), new(7, 20), new(9.5f, 19), new(6.5f, 12.5f), new(12, 12.5f),
    };

    private readonly Rectangle _region;
    private readonly int _outWidth;
    private readonly int _outHeight;
    private readonly GifWriter _gif;
    private readonly Thread _thread;
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DateTime _start = DateTime.UtcNow;
    private volatile bool _stop;
    private PointF _pointer;
    private PointF _click;
    private long _clickAt = -10_000;
    private bool _pointerVisible;

    /// <param name="region">The screen region, in device pixels.</param>
    /// <param name="outputWidth">The width of the GIF; the frames are scaled down to it.</param>
    public ScreenRecorder(string path, Rectangle region, int outputWidth)
    {
        _region = region;
        _outWidth = Math.Min(outputWidth, region.Width);
        _outHeight = (int)Math.Round(region.Height * (double)_outWidth / region.Width);
        _gif = new GifWriter(path, _outWidth, _outHeight);
        _pointer = new PointF(region.Left + region.Width * 0.6f, region.Top + region.Height * 0.7f);
        _thread = new Thread(Run) { IsBackground = true, Name = "ScreenRecorder" };
    }

    /// <summary>Where the pointer is, in device pixels of the screen.</summary>
    public PointF Pointer
    {
        get { lock (_gate) return _pointer; }
        set { lock (_gate) { _pointer = value; _pointerVisible = true; } }
    }

    public void Start() => _thread.Start();

    /// <summary>A click where the pointer is: a ring that grows and fades.</summary>
    public void Click()
    {
        lock (_gate)
        {
            _click = _pointer;
            _clickAt = _clock.ElapsedMilliseconds;
        }
    }

    public void Stop()
    {
        _stop = true;
        _thread.Join();
        _gif.Finish(Now);
    }

    public void Dispose() => _gif.Dispose();

    private DateTime Now => _start + _clock.Elapsed;

    private void Run()
    {
        float scale = (float)_outWidth / _region.Width;
        using var capture = new Bitmap(_region.Width, _region.Height, PixelFormat.Format32bppRgb);
        using var frame = new Bitmap(_outWidth, _outHeight, PixelFormat.Format32bppRgb);
        var pixels = new int[_outWidth * _outHeight];
        while (!_stop)
        {
            long began = _clock.ElapsedMilliseconds;
            DateTime at = Now;
            using (Graphics g = Graphics.FromImage(capture)) g.CopyFromScreen(_region.Location, Point.Empty, _region.Size, CopyPixelOperation.SourceCopy);

            using (Graphics g = Graphics.FromImage(frame))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(capture, new Rectangle(0, 0, _outWidth, _outHeight));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                DrawOverlay(g, scale, began);
            }

            BitmapData data = frame.LockBits(new Rectangle(0, 0, _outWidth, _outHeight), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int y = 0; y < _outHeight; y++) Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * _outWidth, _outWidth);
            }
            finally
            {
                frame.UnlockBits(data);
            }

            for (int i = 0; i < pixels.Length; i++) pixels[i] &= 0xFFFFFF;
            _gif.Add(pixels, at);
            int wait = 100 - (int)(_clock.ElapsedMilliseconds - began);
            if (wait > 0) Thread.Sleep(wait);
        }
    }

    private void DrawOverlay(Graphics g, float scale, long now)
    {
        PointF pointer, click;
        long clickAt;
        bool visible;
        lock (_gate)
        {
            (pointer, click, clickAt, visible) = (_pointer, _click, _clickAt, _pointerVisible);
        }

        PointF ToFrame(PointF p) => new((p.X - _region.Left) * scale, (p.Y - _region.Top) * scale);

        long since = now - clickAt;
        if (since is >= 0 and < 600)
        {
            float t = since / 600f;
            float radius = 10 + 34 * t;
            PointF c = ToFrame(click);
            using var ring = new Pen(Color.FromArgb((int)(230 * (1 - t)), 255, 196, 0), 6);
            using var fill = new SolidBrush(Color.FromArgb((int)(110 * (1 - t)), 255, 214, 0));
            g.FillEllipse(fill, c.X - radius, c.Y - radius, radius * 2, radius * 2);
            g.DrawEllipse(ring, c.X - radius, c.Y - radius, radius * 2, radius * 2);
        }

        if (!visible) return;

        // A very large arrow: 3 times the size of a normal pointer at 100 %, white with a black outline and a shadow.
        PointF tip = ToFrame(pointer);
        const float unit = 3.0f;
        PointF[] Shape(float dx, float dy) => Array.ConvertAll(Arrow, p => new PointF(tip.X + dx + p.X * unit, tip.Y + dy + p.Y * unit));
        using (var shadow = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillPolygon(shadow, Shape(4, 5));
        g.FillPolygon(Brushes.White, Shape(0, 0));
        using var outline = new Pen(Color.Black, 2.5f) { LineJoin = LineJoin.Round };
        g.DrawPolygon(outline, Shape(0, 0));
    }
}
