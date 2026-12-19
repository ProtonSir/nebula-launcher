using System.Drawing.Drawing2D;

namespace PvPPractice;

/// <summary>Thin rounded progress bar. A null Fraction shows a moving block.</summary>
public sealed class ProgressStrip : Control
{
    private double? _fraction = 0;
    private readonly System.Windows.Forms.Timer _timer;
    private int _offset;

    public ProgressStrip()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw
            | ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        _timer = new System.Windows.Forms.Timer { Interval = 30 };
        _timer.Tick += (_, _) =>
        {
            _offset = (_offset + 10) % Math.Max(1, Width + 90);
            Invalidate();
        };
    }

    public double? Fraction
    {
        get => _fraction;
        set
        {
            _fraction = value;
            SyncTimer();
            Invalidate();
        }
    }

    private void SyncTimer()
    {
        if (Visible && !_fraction.HasValue)
        {
            if (!_timer.Enabled)
                _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        SyncTimer();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _timer.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float w = Width;
        float h = Height;
        if (w <= 0 || h <= 0)
            return;

        var trackRect = new RectangleF(0, 0, w, h);
        using var trackBrush = new SolidBrush(Color.FromArgb(44, 39, 62));
        using var fillBrush = new SolidBrush(Color.FromArgb(167, 110, 255));
        using (GraphicsPath track = Ui.Rounded(trackRect, h / 2f))
            e.Graphics.FillPath(trackBrush, track);

        if (_fraction.HasValue)
        {
            double clamped = Math.Clamp(_fraction.Value, 0, 1);
            if (clamped <= 0)
                return;
            float fillWidth = (float)clamped * w;
            if (fillWidth < h)
                fillWidth = h;
            using GraphicsPath fill = Ui.Rounded(new RectangleF(0, 0, Math.Min(fillWidth, w), h), h / 2f);
            e.Graphics.FillPath(fillBrush, fill);
        }
        else
        {
            float blockWidth = Math.Min(90f, w);
            float blockX = _offset - blockWidth;
            if (blockX + blockWidth <= 0 || blockX >= w)
                return;

            Region savedClip = e.Graphics.Clip;
            using (GraphicsPath track = Ui.Rounded(trackRect, h / 2f))
                e.Graphics.SetClip(track, CombineMode.Intersect);
            using (GraphicsPath block = Ui.Rounded(new RectangleF(blockX, 0, blockWidth, h), h / 2f))
                e.Graphics.FillPath(fillBrush, block);
            e.Graphics.Clip = savedClip;
        }
    }
}

internal static class Ui
{
    public static GraphicsPath Rounded(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (diameter <= 1f)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
