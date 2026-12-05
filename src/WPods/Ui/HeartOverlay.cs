using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using WPods.Core;

namespace WPods.Ui;

/// <summary>Win32 calls of <see cref="HeartOverlay"/>.</summary>
internal static unsafe partial class OverlayInterop
{
    [StructLayout(LayoutKind.Sequential)]
    public struct BlendFunction
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UpdateLayeredWindow(nint hwnd, nint hdcDst, Point* pptDst, Size* size, nint hdcSrc, Point* pptSrc, int key, BlendFunction* blend, uint flags);

    [LibraryImport("user32.dll")]
    public static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial int ReleaseDC(nint hwnd, nint dc);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShowWindow(nint hwnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(nint hwnd, out NativeUi.Rect rect);

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static partial nint GetWindowLongPtr(nint hwnd, int index);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static partial nint SetWindowLongPtr(nint hwnd, int index, nint value);

    [LibraryImport("gdi32.dll")]
    public static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteDC(nint dc);

    [LibraryImport("gdi32.dll")]
    public static partial nint SelectObject(nint dc, nint obj);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DeleteObject(nint obj);

    [LibraryImport("gdi32.dll")]
    public static partial nint CreateDIBSection(nint dc, BitmapInfoHeader* info, uint usage, out nint bits, nint section, uint offset);
}

/// <summary>
/// The heart-rate overlay: a topmost, never-activating layered window drawn with GDI+ (per-pixel alpha, no browser
/// process, so it costs next to nothing while a game runs). Locked, it is click-through; unlocked, drag it to move
/// it or scroll over it to resize. It appears above windowed and borderless-windowed games; an exclusive-fullscreen
/// game owns the display and hides every overlay of every app.
/// </summary>
internal sealed unsafe class HeartOverlay : NativeWindow, IDisposable
{
    // Layout at 100 %, in pixels.
    private const float Pad = 10;
    private const float HeartSize = 26;
    private const float Gap = 8;
    private const float LineHeight = 34;
    private const float NumberPx = 26;
    private const float NumberWidth = 44;
    private const float UnitPx = 12;
    private const float UnitWidth = 30;
    private const float GraphWidth = 84;
    private const float GraphHeight = 26;
    private const int MarginDip = 24;
    private const int HistoryLength = 60;

    private const int WmMouseWheel = 0x020A;
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int GwlExStyle = -20;
    private const int SwHide = 0;
    private const int SwShowNoActivate = 4;
    private const uint UlwAlpha = 2;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;
    private static readonly nint HwndTopmost = -1;

    private static readonly PointF[] HeartShape = BuildHeartShape();

    private readonly Action<Point> _moved;
    private readonly Action<int> _scaleStep;
    private readonly System.Windows.Forms.Timer _frameTimer = new() { Interval = 33 };
    private readonly System.Windows.Forms.Timer _topTimer = new() { Interval = 2000 };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Queue<int> _history = new();

    private HeartOverlayConfig _config = HeartOverlayConfig.Default;
    private HeartRateStatus _status;
    private byte? _bpm;
    private bool _visible;
    private bool _placeNext = true;
    private Point _position;

    private nint _memDc;
    private nint _dib;
    private nint _oldBitmap;
    private nint _bits;
    private Size _surface;
    private Bitmap? _bitmap;
    private Font? _numberFont;
    private Font? _unitFont;
    private float _fontScale;

    public HeartOverlay(Action<Point> moved, Action<int> scaleStep)
    {
        _moved = moved;
        _scaleStep = scaleStep;
        CreateHandle(new CreateParams
        {
            Caption = "WPods heart rate",
            Style = NativeUi.WsPopup,
            ExStyle = WsExLayered | NativeUi.WsExTopmost | NativeUi.WsExToolWindow | NativeUi.WsExNoActivate | WsExTransparent,
            X = 0,
            Y = 0,
            Width = 1,
            Height = 1,
        });
        _frameTimer.Tick += (_, _) => Render();
        _topTimer.Tick += (_, _) => KeepOnTop();
    }

    /// <summary>Size in pixels of what is drawn now (empty before the first draw).</summary>
    public Size SurfaceSize => _surface;

    /// <summary>Top-left corner on the virtual screen, as last placed or dragged.</summary>
    public Point Position => _position;

    /// <summary>Applies a (normalized) config: shows, hides, moves and redraws the overlay.</summary>
    public void Configure(HeartOverlayConfig config)
    {
        bool moved = config.X != _config.X || config.Y != _config.Y || config.Scale != _config.Scale;
        bool lockChanged = config.Locked != _config.Locked;
        _config = config;
        if (moved)
        {
            _placeNext = true;
        }
        if (lockChanged)
        {
            nint style = OverlayInterop.GetWindowLongPtr(Handle, GwlExStyle);
            style = config.Locked ? style | WsExTransparent : style & ~(nint)WsExTransparent;
            OverlayInterop.SetWindowLongPtr(Handle, GwlExStyle, style);
            OverlayInterop.SetWindowPos(Handle, 0, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        }
        Refresh();
    }

    /// <summary>The newest heart-rate state of the connected pair (Off with no bpm when none is connected).</summary>
    public void Update(HeartRateStatus status, byte? bpm)
    {
        bool changed = status != _status || bpm != _bpm;
        _status = status;
        _bpm = status == HeartRateStatus.Streaming ? bpm : null;
        if (_bpm is { } value && changed)
        {
            _history.Enqueue(value);
            while (_history.Count > HistoryLength)
            {
                _history.Dequeue();
            }
        }
        if (changed)
        {
            Refresh();
        }
    }

    /// <summary>A display or DPI change: places and draws the overlay again.</summary>
    public void Relayout()
    {
        _placeNext = true;
        Refresh();
    }

    public void Dispose()
    {
        _frameTimer.Dispose();
        _topTimer.Dispose();
        ReleaseSurface();
        _numberFont?.Dispose();
        _unitFont?.Dispose();
        if (Handle != 0)
        {
            DestroyHandle();
        }
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case NativeUi.WmMouseActivate:
                m.Result = NativeUi.MaNoActivate;
                return;
            case NativeUi.WmNcHitTest when !_config.Locked:
                m.Result = NativeUi.HtCaption;
                return;
            case NativeUi.WmExitSizeMove:
                if (OverlayInterop.GetWindowRect(Handle, out NativeUi.Rect rect))
                {
                    _position = new Point(rect.Left, rect.Top);
                    _moved(_position);
                }
                break;
            case WmMouseWheel when !_config.Locked:
                int delta = (short)(((long)m.WParam >> 16) & 0xFFFF);
                _scaleStep(delta > 0 ? 10 : -10);
                return;
        }
        base.WndProc(ref m);
    }

    private bool HasReading => _status == HeartRateStatus.Streaming && _bpm is not null;

    private void Refresh()
    {
        bool show = _config.Enabled && (!_config.Locked || HasReading || !_config.HideWhenNoReading);
        if (show != _visible)
        {
            _visible = show;
            if (show)
            {
                Render();
                OverlayInterop.ShowWindow(Handle, SwShowNoActivate);
                KeepOnTop();
                _topTimer.Start();
            }
            else
            {
                _topTimer.Stop();
                OverlayInterop.ShowWindow(Handle, SwHide);
            }
        }
        bool animate = show && _config.Pulse && HasReading;
        if (animate != _frameTimer.Enabled)
        {
            _frameTimer.Enabled = animate;
        }
        if (show)
        {
            Render();
        }
    }

    // Games and other topmost windows can take the top spot; take it back every few seconds.
    private void KeepOnTop()
    {
        if (_visible)
        {
            OverlayInterop.SetWindowPos(Handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }
    }

    private void Render()
    {
        if (!_visible || Handle == 0)
        {
            return;
        }
        HeartOverlayConfig c = _config;
        // The monitor it sits on (or will be placed on) decides the scale; the primary one when never placed.
        bool saved = c.X is not null && c.Y is not null;
        Point probe = _placeNext ? new Point(c.X ?? 0, c.Y ?? 0) : _position;
        (Rectangle area, uint dpi) = _placeNext && !saved ? NativeUi.PrimaryMonitor() : NativeUi.MonitorAt(probe);
        float s = c.Scale / 100f * dpi / 96f;

        bool heart = c.Style != "bpm";
        bool graph = c.Style == "graph";
        float width = Pad + NumberWidth;
        if (heart)
        {
            width += HeartSize + Gap;
        }
        if (c.ShowUnit)
        {
            width += 4 + UnitWidth;
        }
        if (graph)
        {
            width += Gap + GraphWidth;
        }
        width += Pad;
        float height = (2 * Pad) + LineHeight;
        int w = Math.Max(1, (int)MathF.Ceiling(width * s));
        int h = Math.Max(1, (int)MathF.Ceiling(height * s));

        if (!EnsureSurface(w, h) || _bitmap is null)
        {
            return;
        }
        EnsureFonts(s);
        Color accent = AccentColor(c);
        using (Graphics g = Graphics.FromImage(_bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.Clear(Color.Transparent);
            Draw(g, c, s, w, h, heart, graph, accent);
        }

        var blend = new OverlayInterop.BlendFunction
        {
            BlendOp = 0,
            BlendFlags = 0,
            SourceConstantAlpha = (byte)Math.Clamp(c.Opacity * 255 / 100, 0, 255),
            AlphaFormat = 1,
        };
        var size = new Size(w, h);
        var source = new Point(0, 0);
        if (_placeNext)
        {
            _position = ResolvePosition(c, area, w, h);
        }
        Point destination = _position;
        Point* destinationPtr = _placeNext ? &destination : null;
        OverlayInterop.UpdateLayeredWindow(Handle, 0, destinationPtr, &size, _memDc, &source, 0, &blend, UlwAlpha);
        _placeNext = false;
    }

    private static Point ResolvePosition(HeartOverlayConfig c, Rectangle area, int w, int h)
    {
        if (c.X is not { } x || c.Y is not { } y)
        {
            int margin = (int)MathF.Round(MarginDip * (NativeUi.PrimaryMonitor().Dpi / 96f));
            return new Point(area.Right - w - margin, area.Top + margin);
        }
        // Keep it on a display that still exists (a monitor was unplugged or the layout changed).
        (Rectangle work, _) = NativeUi.MonitorAt(new Point(x, y));
        return new Point(
            Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w)),
            Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h)));
    }

    private void Draw(Graphics g, HeartOverlayConfig c, float s, int w, int h, bool heart, bool graph, Color accent)
    {
        bool editing = !c.Locked;
        if (c.Background || editing)
        {
            using GraphicsPath pill = RoundedRect(new RectangleF(0.5f, 0.5f, w - 1, h - 1), 14 * s);
            using var fill = new SolidBrush(Color.FromArgb(c.Background ? 170 : 90, 14, 14, 18));
            g.FillPath(fill, pill);
            if (editing)
            {
                using var outline = new Pen(Color.FromArgb(220, 255, 255, 255), Math.Max(1f, 1.5f * s)) { DashStyle = DashStyle.Dash };
                g.DrawPath(outline, pill);
            }
        }

        float x = Pad * s;
        float mid = h / 2f;
        if (heart)
        {
            float beat = c.Pulse && HasReading ? BeatScale() : 1f;
            float size = HeartSize * s * beat;
            DrawHeart(g, accent, x + (HeartSize * s / 2f), mid, size);
            x += (HeartSize + Gap) * s;
        }

        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
        };
        using var white = new SolidBrush(Color.White);
        string number = HasReading ? _bpm!.Value.ToString(CultureInfo.InvariantCulture) : "--";
        g.DrawString(number, _numberFont!, white, new RectangleF(x, 0, NumberWidth * s, h), format);
        x += NumberWidth * s;
        if (c.ShowUnit)
        {
            using var dim = new SolidBrush(Color.FromArgb(200, 255, 255, 255));
            x += 4 * s;
            // Sits on the number's baseline side, not centred, like a unit label.
            using var unitFormat = new StringFormat(format) { LineAlignment = StringAlignment.Near };
            g.DrawString("BPM", _unitFont!, dim, new RectangleF(x, mid - (2 * s), UnitWidth * s, h / 2f), unitFormat);
            x += UnitWidth * s;
        }
        if (graph)
        {
            x += Gap * s;
            DrawGraph(g, accent, new RectangleF(x, mid - (GraphHeight * s / 2f), GraphWidth * s, GraphHeight * s), s);
        }
    }

    private void DrawGraph(Graphics g, Color accent, RectangleF box, float s)
    {
        using var axis = new Pen(Color.FromArgb(60, 255, 255, 255), Math.Max(1f, s));
        g.DrawLine(axis, box.Left, box.Bottom, box.Right, box.Bottom);
        if (_history.Count < 2)
        {
            return;
        }
        int[] values = [.. _history];
        int min = values.Min();
        int max = values.Max();
        // At least a 20 bpm window so a steady pulse does not look like a wild swing.
        int span = Math.Max(20, max - min);
        float centre = (min + max) / 2f;
        var points = new PointF[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            float px = box.Left + (box.Width * i / (HistoryLength - 1));
            float py = box.Bottom - (box.Height * (((values[i] - centre) / span) + 0.5f));
            points[i] = new PointF(px, Math.Clamp(py, box.Top, box.Bottom));
        }
        // The line grows from the right so the newest sample is always at the edge.
        float shift = box.Right - points[^1].X;
        for (int i = 0; i < points.Length; i++)
        {
            points[i].X += shift;
        }
        using var line = new Pen(accent, Math.Max(1.5f, 2f * s)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.SetClip(box);
        g.DrawLines(line, points);
        g.ResetClip();
    }

    // A quick double thump per beat: a strong peak, then a weaker one.
    private float BeatScale()
    {
        double period = 60.0 / Math.Max(30, (int)_bpm!.Value);
        double phase = (_clock.Elapsed.TotalSeconds % period) / period;
        double pulse = phase < 0.14
            ? Math.Sin(phase / 0.14 * Math.PI)
            : phase is >= 0.2 and < 0.34 ? 0.55 * Math.Sin((phase - 0.2) / 0.14 * Math.PI) : 0;

        return 1f + (0.22f * (float)pulse);
    }

    private static void DrawHeart(Graphics g, Color color, float cx, float cy, float size)
    {
        var points = new PointF[HeartShape.Length];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = new PointF(cx + (HeartShape[i].X * size), cy + (HeartShape[i].Y * size));
        }
        using var brush = new SolidBrush(color);
        g.FillPolygon(brush, points);
    }

    // The classic parametric heart, scaled so its widest point is 1 and centred on its bounding box.
    private static PointF[] BuildHeartShape()
    {
        const int count = 72;
        var raw = new PointF[count];
        for (int i = 0; i < count; i++)
        {
            double t = i * 2 * Math.PI / count;
            double x = 16 * Math.Pow(Math.Sin(t), 3);
            double y = (13 * Math.Cos(t)) - (5 * Math.Cos(2 * t)) - (2 * Math.Cos(3 * t)) - Math.Cos(4 * t);
            raw[i] = new PointF((float)x, (float)-y);
        }
        float minY = raw.Min(p => p.Y);
        float maxY = raw.Max(p => p.Y);
        float midY = (minY + maxY) / 2f;
        var shape = new PointF[count];
        for (int i = 0; i < count; i++)
        {
            shape[i] = new PointF(raw[i].X / 32f, (raw[i].Y - midY) / 32f);
        }

        return shape;
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();

        return path;
    }

    private Color AccentColor(HeartOverlayConfig c)
    {
        if (c.ColorMode == "zones" && HasReading)
        {
            return _bpm!.Value switch
            {
                < 60 => Color.FromArgb(0x4F, 0xC3, 0xF7),
                < 100 => Color.FromArgb(0x4C, 0xD9, 0x64),
                < 140 => Color.FromArgb(0xFF, 0xD6, 0x0A),
                < 170 => Color.FromArgb(0xFF, 0x9F, 0x0A),
                _ => Color.FromArgb(0xFF, 0x45, 0x3A),
            };
        }

        return ColorTranslator.FromHtml(c.Color);
    }

    private void EnsureFonts(float scale)
    {
        if (_numberFont is not null && Math.Abs(scale - _fontScale) < 0.001f)
        {
            return;
        }
        _numberFont?.Dispose();
        _unitFont?.Dispose();
        _numberFont = new Font("Segoe UI", NumberPx * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        _unitFont = new Font("Segoe UI", UnitPx * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        _fontScale = scale;
    }

    // One 32-bit premultiplied DIB section the GDI+ bitmap draws straight into; UpdateLayeredWindow reads it.
    private bool EnsureSurface(int w, int h)
    {
        if (_bitmap is not null && _surface.Width == w && _surface.Height == h)
        {
            return true;
        }
        ReleaseSurface();
        nint screen = OverlayInterop.GetDC(0);
        try
        {
            _memDc = OverlayInterop.CreateCompatibleDC(screen);
            var info = new OverlayInterop.BitmapInfoHeader
            {
                Size = (uint)sizeof(OverlayInterop.BitmapInfoHeader),
                Width = w,
                // Negative: top-down rows, matching GDI+.
                Height = -h,
                Planes = 1,
                BitCount = 32,
            };
            _dib = OverlayInterop.CreateDIBSection(screen, &info, 0, out _bits, 0, 0);
        }
        finally
        {
            OverlayInterop.ReleaseDC(0, screen);
        }
        if (_memDc == 0 || _dib == 0 || _bits == 0)
        {
            ReleaseSurface();
            return false;
        }
        _oldBitmap = OverlayInterop.SelectObject(_memDc, _dib);
        _bitmap = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, _bits);
        _surface = new Size(w, h);
        return true;
    }

    private void ReleaseSurface()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        if (_memDc != 0 && _oldBitmap != 0)
        {
            OverlayInterop.SelectObject(_memDc, _oldBitmap);
        }
        if (_dib != 0)
        {
            OverlayInterop.DeleteObject(_dib);
        }
        if (_memDc != 0)
        {
            OverlayInterop.DeleteDC(_memDc);
        }
        _memDc = 0;
        _dib = 0;
        _oldBitmap = 0;
        _bits = 0;
        _surface = Size.Empty;
    }
}
