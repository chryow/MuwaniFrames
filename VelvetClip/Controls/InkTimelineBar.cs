using System.Drawing;
using System.Windows.Forms;

namespace VelvetClip.Controls;

public enum TrimHandleKind
{
    None,
    In,
    Out
}

/// <summary>
/// Custom-painted Editorial E-Ink Timeline Trim Bar with draggable IN and OUT sharp handles,
/// #B84A39 vermilion active trim range highlight, ruler ticks, and live scrub preview callbacks.
/// </summary>
public sealed class InkTimelineBar : Control
{
    private TimeSpan _duration = TimeSpan.Zero;
    private TimeSpan _trimIn = TimeSpan.Zero;
    private TimeSpan _trimOut = TimeSpan.Zero;
    private TrimHandleKind _activeDrag = TrimHandleKind.None;
    private TrimHandleKind _hoveredHandle = TrimHandleKind.None;

    private const int PaddingX = 12;
    private const int HandleWidth = 10;
    private const double MinTrimGapSeconds = 0.25;

    public event EventHandler? TrimChanged;
    public event EventHandler<TimeSpan>? ScrubPreviewRequested;

    public InkTimelineBar()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.Selectable,
            true);
        DoubleBuffered = true;
        Cursor = Cursors.Hand;
        Font = Theme.MonoSmall;
        Size = new Size(700, 38);
    }

    public TimeSpan Duration => _duration;
    public TimeSpan TrimIn => _trimIn;
    public TimeSpan TrimOut => _trimOut;

    public void SetClipDuration(TimeSpan duration)
    {
        _duration = duration > TimeSpan.Zero ? duration : TimeSpan.Zero;
        _trimIn = TimeSpan.Zero;
        _trimOut = _duration;
        Invalidate();
    }

    public void SetTrimRange(TimeSpan trimIn, TimeSpan trimOut, bool raiseEvents = false)
    {
        if (_duration <= TimeSpan.Zero)
        {
            _trimIn = TimeSpan.Zero;
            _trimOut = TimeSpan.Zero;
            Invalidate();
            return;
        }

        double maxSec = _duration.TotalSeconds;
        double minGap = Math.Min(MinTrimGapSeconds, maxSec * 0.25);

        double inSec = Math.Clamp(trimIn.TotalSeconds, 0, Math.Max(0, maxSec - minGap));
        double outSec = Math.Clamp(trimOut.TotalSeconds, inSec + minGap, maxSec);

        _trimIn = TimeSpan.FromSeconds(inSec);
        _trimOut = TimeSpan.FromSeconds(outSec);
        Invalidate();

        if (raiseEvents)
        {
            TrimChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private Rectangle TrackRect => new(PaddingX, 14, Math.Max(20, Width - PaddingX * 2), 14);

    private int TimeToX(TimeSpan ts)
    {
        var track = TrackRect;
        if (_duration <= TimeSpan.Zero)
        {
            return track.Left;
        }
        double frac = Math.Clamp(ts.TotalSeconds / _duration.TotalSeconds, 0.0, 1.0);
        return track.Left + (int)Math.Round(frac * track.Width);
    }

    private TimeSpan XToTime(int x)
    {
        var track = TrackRect;
        if (_duration <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }
        double frac = Math.Clamp((x - track.Left) / (double)Math.Max(1, track.Width), 0.0, 1.0);
        return TimeSpan.FromSeconds(frac * _duration.TotalSeconds);
    }

    private Rectangle GetInHandleRect()
    {
        int x = TimeToX(_trimIn);
        return new Rectangle(x - HandleWidth / 2, 10, HandleWidth, 22);
    }

    private Rectangle GetOutHandleRect()
    {
        int x = TimeToX(_trimOut);
        return new Rectangle(x - HandleWidth / 2, 10, HandleWidth, 22);
    }

    private TrimHandleKind HitTestHandle(Point pt)
    {
        if (_duration <= TimeSpan.Zero)
        {
            return TrimHandleKind.None;
        }

        var inRect = Rectangle.Inflate(GetInHandleRect(), 4, 4);
        var outRect = Rectangle.Inflate(GetOutHandleRect(), 4, 4);

        bool hitIn = inRect.Contains(pt);
        bool hitOut = outRect.Contains(pt);

        if (hitIn && hitOut)
        {
            int distIn = Math.Abs(pt.X - TimeToX(_trimIn));
            int distOut = Math.Abs(pt.X - TimeToX(_trimOut));
            return distIn <= distOut ? TrimHandleKind.In : TrimHandleKind.Out;
        }

        if (hitIn) return TrimHandleKind.In;
        if (hitOut) return TrimHandleKind.Out;
        return TrimHandleKind.None;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (!Enabled || _duration <= TimeSpan.Zero || e.Button != MouseButtons.Left)
        {
            return;
        }

        var hit = HitTestHandle(e.Location);
        if (hit == TrimHandleKind.None)
        {
            // Click directly on the track snaps the nearest handle for effortless trimming
            int distIn = Math.Abs(e.X - TimeToX(_trimIn));
            int distOut = Math.Abs(e.X - TimeToX(_trimOut));
            hit = distIn <= distOut ? TrimHandleKind.In : TrimHandleKind.Out;
        }

        _activeDrag = hit;
        ApplyDragAtX(e.X);
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!Enabled || _duration <= TimeSpan.Zero)
        {
            return;
        }

        if (_activeDrag != TrimHandleKind.None)
        {
            ApplyDragAtX(e.X);
        }
        else
        {
            var hover = HitTestHandle(e.Location);
            if (hover != _hoveredHandle)
            {
                _hoveredHandle = hover;
                Cursor = hover != TrimHandleKind.None ? Cursors.SizeWE : Cursors.Hand;
                Invalidate();
            }
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_activeDrag != TrimHandleKind.None)
        {
            _activeDrag = TrimHandleKind.None;
            Invalidate();
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoveredHandle != TrimHandleKind.None)
        {
            _hoveredHandle = TrimHandleKind.None;
            Invalidate();
        }
        base.OnMouseLeave(e);
    }

    private void ApplyDragAtX(int x)
    {
        double targetSec = XToTime(x).TotalSeconds;
        double maxSec = _duration.TotalSeconds;
        double minGap = Math.Min(MinTrimGapSeconds, maxSec * 0.25);

        if (_activeDrag == TrimHandleKind.In)
        {
            double clamped = Math.Clamp(targetSec, 0, Math.Max(0, _trimOut.TotalSeconds - minGap));
            _trimIn = TimeSpan.FromSeconds(clamped);
            Invalidate();
            TrimChanged?.Invoke(this, EventArgs.Empty);
            ScrubPreviewRequested?.Invoke(this, _trimIn);
        }
        else if (_activeDrag == TrimHandleKind.Out)
        {
            double clamped = Math.Clamp(targetSec, Math.Min(maxSec, _trimIn.TotalSeconds + minGap), maxSec);
            _trimOut = TimeSpan.FromSeconds(clamped);
            Invalidate();
            TrimChanged?.Invoke(this, EventArgs.Empty);
            ScrubPreviewRequested?.Invoke(this, _trimOut);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Paper);

        var track = TrackRect;

        // Top editorial ruler ticks
        int tickCount = 20;
        for (int i = 0; i <= tickCount; i++)
        {
            int tx = track.Left + (int)Math.Round((i / (double)tickCount) * track.Width);
            int tickH = i % 5 == 0 ? 7 : 4;
            Theme.DrawVerticalRule(g, tx, track.Top - tickH - 1, track.Top - 2, i % 5 == 0 ? Theme.Graphite : Theme.Rule);
        }

        // Unselected track background (#EFECE6)
        using (var bgBrush = new SolidBrush(Theme.Surface))
        {
            g.FillRectangle(bgBrush, track);
        }

        if (_duration > TimeSpan.Zero)
        {
            int inX = TimeToX(_trimIn);
            int outX = TimeToX(_trimOut);

            // Active trim range highlight (#B84A39 vermilion fill with crisp ink top/bottom edges)
            int selW = Math.Max(1, outX - inX);
            var selRect = new Rectangle(inX, track.Top, selW, track.Height);
            using (var stampBrush = new SolidBrush(Enabled ? Theme.Stamp : Theme.Graphite))
            {
                g.FillRectangle(stampBrush, selRect);
            }

            // Border around entire track
            Theme.DrawSharpBorder(g, track, Enabled ? Theme.Ink : Theme.Rule);

            // Draw IN and OUT sharp rectangular handles
            DrawHandle(g, GetInHandleRect(), "IN", _activeDrag == TrimHandleKind.In || _hoveredHandle == TrimHandleKind.In);
            DrawHandle(g, GetOutHandleRect(), "OUT", _activeDrag == TrimHandleKind.Out || _hoveredHandle == TrimHandleKind.Out);
        }
        else
        {
            Theme.DrawSharpBorder(g, track, Theme.Rule);
            TextRenderer.DrawText(
                g,
                "TIMELINE INACTIVE — LOAD A CLIP TO TRIM",
                Theme.MonoSmall,
                track,
                Theme.Graphite,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    private void DrawHandle(Graphics g, Rectangle rect, string tag, bool active)
    {
        Color fill = !Enabled ? Theme.Graphite : (active ? Theme.Stamp : Theme.Ink);
        using (var brush = new SolidBrush(fill))
        {
            g.FillRectangle(brush, rect);
        }

        // Crisp paper hairline grip stripe down center of handle
        int cx = rect.Left + rect.Width / 2;
        Theme.DrawVerticalRule(g, cx, rect.Top + 4, rect.Bottom - 5, Theme.Paper);

        // Tiny editorial tag above handle when active
        if (active)
        {
            var tagRect = new Rectangle(rect.Left - 8, 0, rect.Width + 16, 11);
            TextRenderer.DrawText(
                g,
                tag,
                Theme.MonoSmall,
                tagRect,
                Theme.Stamp,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.SingleLine);
        }
    }
}
