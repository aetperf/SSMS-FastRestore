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
/// on each frame (the real pointer is not in screen captures) and a yellow ring where it clicks. <see cref="ZoomTo"/>
/// films a part of the region only, scaled up to the size of the GIF, with an eased camera move.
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
    private RectangleF _viewFrom;
    private RectangleF _viewTo;
    private long _viewAt;
    private int _viewDuration;
    private long _heldSince = -1;
    private long _cutMs;
    private Rectangle _mask;

    /// <param name="region">The screen region, in device pixels.</param>
    /// <param name="outputWidth">The width of the GIF; the frames are scaled down to it.</param>
    public ScreenRecorder(string path, Rectangle region, int outputWidth)
    {
        _region = region;
        _outWidth = Math.Min(outputWidth, region.Width);
        _outHeight = (int)Math.Round(region.Height * (double)_outWidth / region.Width);
        _gif = new GifWriter(path, _outWidth, _outHeight);
        _pointer = new PointF(region.Left + region.Width * 0.6f, region.Top + region.Height * 0.7f);
        _viewFrom = _viewTo = region;
        _thread = new Thread(Run) { IsBackground = true, Name = "ScreenRecorder" };
    }

    /// <summary>Where the pointer is, in device pixels of the screen.</summary>
    public PointF Pointer
    {
        get { lock (_gate) return _pointer; }
        set { lock (_gate) { _pointer = value; _pointerVisible = true; } }
    }

    /// <summary>No pointer drawn until it moves again (keyboard input).</summary>
    public void HidePointer()
    {
        lock (_gate) _pointerVisible = false;
    }

    public void Start() => _thread.Start();

    /// <summary>Frames GDI+ could not draw (skipped).</summary>
    public int Errors { get; private set; }

    /// <summary>Frames written to the GIF.</summary>
    public int Frames { get; private set; }

    /// <summary>A click where the pointer is: a ring that grows and fades.</summary>
    public void Click()
    {
        lock (_gate)
        {
            _click = _pointer;
            _clickAt = _clock.ElapsedMilliseconds;
        }
    }

    /// <summary>
    /// Moves the camera, in <paramref name="milliseconds"/>, to show <paramref name="focus"/> (screen device pixels),
    /// widened to the shape of the GIF and kept inside the region; at most <paramref name="maxZoom"/> times larger.
    /// </summary>
    public void ZoomTo(RectangleF focus, double maxZoom = 2.5, int milliseconds = 700)
    {
        float aspect = (float)_region.Width / _region.Height;
        float width = Math.Max(focus.Width, focus.Height * aspect);
        width = Math.Max(width, (float)(_region.Width / maxZoom));
        width = Math.Min(width, _region.Width);
        float height = width / aspect;
        float left = focus.Left + focus.Width / 2 - width / 2, top = focus.Top + focus.Height / 2 - height / 2;
        left = Math.Max(_region.Left, Math.Min(left, _region.Right - width));
        top = Math.Max(_region.Top, Math.Min(top, _region.Bottom - height));
        MoveView(new RectangleF(left, top, width, height), milliseconds);
    }

    /// <summary>
    /// No frames until <see cref="Resume"/>, and that time cut from the video (no freeze): what happens meanwhile, off
    /// camera, is not seen.
    /// </summary>
    public void Hold()
    {
        lock (_gate)
        {
            if (_heldSince < 0) _heldSince = _clock.ElapsedMilliseconds;
        }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_heldSince < 0) return;
            _cutMs += _clock.ElapsedMilliseconds - _heldSince;
            _heldSince = -1;
        }
    }

    /// <summary>
    /// A screen area (device pixels) painted over in every frame with the color of its bottom-right corner; empty for
    /// none.
    /// </summary>
    public void Mask(Rectangle area)
    {
        lock (_gate) _mask = area;
    }

    /// <summary>Back to the whole region.</summary>
    public void ZoomOut(int milliseconds = 700) => MoveView(_region, milliseconds);

    private void MoveView(RectangleF target, int milliseconds)
    {
        lock (_gate)
        {
            _viewFrom = ViewAt(_clock.ElapsedMilliseconds);
            _viewTo = target;
            _viewAt = _clock.ElapsedMilliseconds;
            _viewDuration = Math.Max(1, milliseconds);
        }
    }

    /// <summary>The part of the region shown at <paramref name="now"/> (eased in and out). Under the lock.</summary>
    private RectangleF ViewAt(long now)
    {
        double t = _viewDuration == 0 ? 1 : Math.Min(1, Math.Max(0, (now - _viewAt) / (double)_viewDuration));
        float e = (float)(t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2);
        float Lerp(float a, float b) => a + (b - a) * e;
        return new RectangleF(Lerp(_viewFrom.Left, _viewTo.Left), Lerp(_viewFrom.Top, _viewTo.Top), Lerp(_viewFrom.Width, _viewTo.Width), Lerp(_viewFrom.Height, _viewTo.Height));
    }

    public void Stop()
    {
        _stop = true;
        _thread.Join();
        _gif.Finish(Now);
    }

    public void Dispose() => _gif.Dispose();

    private DateTime Now
    {
        get
        {
            lock (_gate) return _start + _clock.Elapsed - TimeSpan.FromMilliseconds(_cutMs);
        }
    }

    private void Run()
    {
        using var capture = new Bitmap(_region.Width, _region.Height, PixelFormat.Format32bppRgb);
        using var frame = new Bitmap(_outWidth, _outHeight, PixelFormat.Format32bppRgb);
        var pixels = new int[_outWidth * _outHeight];
        while (!_stop)
        {
            long began = _clock.ElapsedMilliseconds;
            bool held;
            Rectangle mask;
            lock (_gate) (held, mask) = (_heldSince >= 0, _mask);
            if (held)
            {
                Thread.Sleep(20);
                continue;
            }

            DateTime at = Now;
            var local = Rectangle.Intersect(new Rectangle(mask.Left - _region.Left, mask.Top - _region.Top, mask.Width, mask.Height), new Rectangle(Point.Empty, _region.Size));
            try
            {
                // CAPTUREBLT: the layered windows too (the context menus of SSMS); CopyFromScreen refuses it on .NET Framework.
                using (Graphics g = Graphics.FromImage(capture))
                    CopyScreen(g, _region);
                if (!mask.IsEmpty && local.Width > 4 && local.Height > 4)
                {
                    Color under = capture.GetPixel(local.Right - 3, local.Bottom - 3);
                    using Graphics g = Graphics.FromImage(capture);
                    using var fill = new SolidBrush(under);
                    g.FillRectangle(fill, local);
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or InvalidOperationException or ArgumentException)
            {
                // the screen cannot be read for a moment (a secure desktop, a session switch): no frame
                if (Errors++ == 0) Console.Error.WriteLine("ScreenRecorder: capture skipped: " + ex);
                Thread.Sleep(50);
                continue;
            }

            RectangleF view;
            lock (_gate) view = ViewAt(began);
            try
            {
                using (Graphics g = Graphics.FromImage(frame))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    var source = new RectangleF(view.Left - _region.Left, view.Top - _region.Top, view.Width, view.Height);
                    g.DrawImage(capture, new RectangleF(0, 0, _outWidth, _outHeight), source, GraphicsUnit.Pixel);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    DrawOverlay(g, view, began);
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
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException or ArgumentException or OverflowException)
            {
                // a frame GDI+ cannot draw (a degenerate view, a pointer far off): skipped, told once
                if (Errors++ == 0) Console.Error.WriteLine("ScreenRecorder: frame skipped: " + ex);
                Thread.Sleep(50);
                continue;
            }

            for (int i = 0; i < pixels.Length; i++) pixels[i] &= 0xFFFFFF;
            _gif.Add(pixels, at);
            Frames++;
            int wait = 100 - (int)(_clock.ElapsedMilliseconds - began);
            if (wait > 0) Thread.Sleep(wait);
        }
    }

    private const int SrcCopy = 0x00CC0020;
    private const int CaptureBlt = 0x40000000;

    private static void CopyScreen(Graphics target, Rectangle region)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            IntPtr hdc = target.GetHdc();
            try
            {
                if (!BitBlt(hdc, 0, 0, region.Width, region.Height, screen, region.Left, region.Top, SrcCopy | CaptureBlt))
                    throw new System.ComponentModel.Win32Exception();
            }
            finally
            {
                target.ReleaseHdc(hdc);
            }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, int operation);

    /// <summary>The pointer and the click ring, at the same size whatever the zoom.</summary>
    private void DrawOverlay(Graphics g, RectangleF view, long now)
    {
        float scale = _outWidth / view.Width;
        PointF pointer, click;
        long clickAt;
        bool visible;
        lock (_gate)
        {
            (pointer, click, clickAt, visible) = (_pointer, _click, _clickAt, _pointerVisible);
        }

        PointF ToFrame(PointF p) => new((p.X - view.Left) * scale, (p.Y - view.Top) * scale);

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
