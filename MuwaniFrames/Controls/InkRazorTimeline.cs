using System.Drawing;
using System.Windows.Forms;
using MuwaniFrames.Core.Engine;

namespace MuwaniFrames.Controls;

/// <summary>
/// Custom-painted DaVinci-style Editorial E-Ink Razor Timeline with KEEP/CUT segments,
/// diagonal cross-hatch cut regions, draggable razor cut boundaries, and vermilion playhead needle.
/// Strictly 0px sharp geometry, DoubleBuffered, zero gradients/shadows.
/// </summary>
public sealed class InkRazorTimeline : Control
{
    private const int PaddingX = 10;
    private const int RulerHeight = 14;
    private const int TrackHeight = 28;
    private const int BoundaryHitTolerancePx = 5;

    private TimelineEditorState _state = new();
    private bool _draggingPlayhead;
    private int _draggingBoundaryIndex = -1;
    private int _hoveredBoundaryIndex = -1;

    public event EventHandler? StateChanged;
    public event EventHandler<TimeSpan>? ScrubPreviewRequested;

    public InkRazorTimeline()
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
        Size = new Size(728, 44);
    }

    public TimelineEditorState State
    {
        get => _state;
        set
        {
            _state = value ?? new TimelineEditorState();
            Invalidate();
        }
    }

    private Rectangle TrackRect => new(PaddingX, RulerHeight, Math.Max(20, Width - PaddingX * 2), TrackHeight);

    private int TimeToX(double seconds)
    {
        var track = TrackRect;
        if (!_state.HasClip || _state.ClipDurationSeconds <= 0)
        {
            return track.Left;
        }
        double frac = Math.Clamp(seconds / _state.ClipDurationSeconds, 0.0, 1.0);
        return track.Left + (int)Math.Round(frac * track.Width);
    }

    private double XToTime(int x)
    {
        var track = TrackRect;
        if (!_state.HasClip || _state.ClipDurationSeconds <= 0)
        {
            return 0;
        }
        double frac = Math.Clamp((x - track.Left) / (double)Math.Max(1, track.Width), 0.0, 1.0);
        return frac * _state.ClipDurationSeconds;
    }

    private int HitTestBoundary(Point pt)
    {
        if (!_state.HasClip || _state.Segments.Count < 2)
        {
            return -1;
        }

        var track = TrackRect;
        if (pt.Y < track.Top - 2 || pt.Y > track.Bottom + 2)
        {
            return -1;
        }

        int bestIdx = -1;
        int bestDist = BoundaryHitTolerancePx + 1;

        for (int i = 0; i < _state.Segments.Count - 1; i++)
        {
            int bx = TimeToX(_state.Segments[i].EndSeconds);
            int dist = Math.Abs(pt.X - bx);
            if (dist <= BoundaryHitTolerancePx && dist < bestDist)
            {
                bestDist = dist;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (!Enabled || !_state.HasClip || e.Button != MouseButtons.Left)
        {
            return;
        }

        int boundaryIdx = HitTestBoundary(e.Location);
        if (boundaryIdx >= 0)
        {
            _draggingBoundaryIndex = boundaryIdx;
            _state.PushUndoSnapshot();
            Cursor = Cursors.SizeWE;
            Invalidate();
            base.OnMouseDown(e);
            return;
        }

        _draggingPlayhead = true;
        double targetSec = XToTime(e.X);
        _state.SetPlayhead(targetSec, syncSelection: true);
        Invalidate();
        StateChanged?.Invoke(this, EventArgs.Empty);
        ScrubPreviewRequested?.Invoke(this, TimeSpan.FromSeconds(_state.PlayheadSeconds));
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!Enabled || !_state.HasClip)
        {
            return;
        }

        if (_draggingBoundaryIndex >= 0)
        {
            double newTime = XToTime(e.X);
            if (_state.MoveBoundary(_draggingBoundaryIndex, newTime, recordUndo: false))
            {
                double boundaryTime = _state.Segments[_draggingBoundaryIndex].EndSeconds;
                _state.SetPlayhead(boundaryTime, syncSelection: false);
                Invalidate();
                StateChanged?.Invoke(this, EventArgs.Empty);
                ScrubPreviewRequested?.Invoke(this, TimeSpan.FromSeconds(boundaryTime));
            }
        }
        else if (_draggingPlayhead)
        {
            double targetSec = XToTime(e.X);
            _state.SetPlayhead(targetSec, syncSelection: true);
            Invalidate();
            StateChanged?.Invoke(this, EventArgs.Empty);
            ScrubPreviewRequested?.Invoke(this, TimeSpan.FromSeconds(_state.PlayheadSeconds));
        }
        else
        {
            int hover = HitTestBoundary(e.Location);
            if (hover != _hoveredBoundaryIndex)
            {
                _hoveredBoundaryIndex = hover;
                Cursor = hover >= 0 ? Cursors.SizeWE : Cursors.Hand;
                Invalidate();
            }
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_draggingBoundaryIndex >= 0 || _draggingPlayhead)
        {
            _draggingBoundaryIndex = -1;
            _draggingPlayhead = false;
            int hover = HitTestBoundary(e.Location);
            _hoveredBoundaryIndex = hover;
            Cursor = hover >= 0 ? Cursors.SizeWE : Cursors.Hand;
            Invalidate();
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (!Enabled || !_state.HasClip || e.Button != MouseButtons.Left)
        {
            return;
        }

        var track = TrackRect;
        if (track.Contains(e.Location) && HitTestBoundary(e.Location) < 0)
        {
            int segIdx = _state.FindSegmentIndexAt(XToTime(e.X));
            if (segIdx >= 0 && _state.ToggleCut(segIdx))
            {
                Invalidate();
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        base.OnMouseDoubleClick(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        if (_hoveredBoundaryIndex >= 0 && _draggingBoundaryIndex < 0)
        {
            _hoveredBoundaryIndex = -1;
            Cursor = Cursors.Hand;
            Invalidate();
        }
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Paper);

        var track = TrackRect;

        // Top editorial ruler ticks
        int tickCount = 24;
        for (int i = 0; i <= tickCount; i++)
        {
            int tx = track.Left + (int)Math.Round((i / (double)tickCount) * track.Width);
            bool major = i % 6 == 0;
            int tickH = major ? 7 : 4;
            Theme.DrawVerticalRule(g, tx, track.Top - tickH - 1, track.Top - 2, major ? Theme.Graphite : Theme.Rule);
        }

        if (!_state.HasClip)
        {
            using (var bg = new SolidBrush(Theme.Surface))
            {
                g.FillRectangle(bg, track);
            }
            Theme.DrawSharpBorder(g, track, Theme.Rule);
            TextRenderer.DrawText(
                g,
                "TIMELINE INACTIVE — LOAD A CLIP TO RAZOR-EDIT & CUT",
                Theme.MonoSmall,
                track,
                Theme.Graphite,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            return;
        }

        // Paint each segment (KEEP vs CUT)
        for (int i = 0; i < _state.Segments.Count; i++)
        {
            var seg = _state.Segments[i];
            int x1 = TimeToX(seg.StartSeconds);
            int x2 = TimeToX(seg.EndSeconds);
            int w = Math.Max(1, x2 - x1);
            var segRect = new Rectangle(x1, track.Top, w, track.Height);
            bool selected = i == _state.SelectedSegmentIndex;

            if (seg.IsKept)
            {
                using (var fill = new SolidBrush(Enabled ? Theme.Stamp : Theme.Graphite))
                {
                    g.FillRectangle(fill, segRect);
                }

                // Crisp #1A1A1A top/bottom ink borders on KEEP segments
                Theme.DrawHorizontalRule(g, segRect.Left, segRect.Right - 1, segRect.Top, Theme.Ink);
                Theme.DrawHorizontalRule(g, segRect.Left, segRect.Right - 1, segRect.Bottom - 1, Theme.Ink);

                if (selected && Enabled)
                {
                    // Subtle inner top/bottom 2px ink focus bar (zero blur, strict 0px geometry)
                    Theme.DrawHorizontalRule(g, segRect.Left, segRect.Right - 1, segRect.Top + 1, Theme.Ink);
                    Theme.DrawHorizontalRule(g, segRect.Left, segRect.Right - 1, segRect.Bottom - 2, Theme.Ink);
                }

                if (w >= 42)
                {
                    string label = _state.Segments.Count == 1 ? "KEEP" : $"#{i + 1} KEEP";
                    TextRenderer.DrawText(
                        g,
                        label,
                        Theme.MonoSmall,
                        segRect,
                        Theme.Paper,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }
            }
            else
            {
                // CUT segment: muted #EFECE6 surface with crisp 1px #D4D0C8 diagonal cross-hatch lines
                using (var bg = new SolidBrush(Theme.Surface))
                {
                    g.FillRectangle(bg, segRect);
                }

                DrawDiagonalCrossHatch(g, segRect, Theme.Rule);

                Theme.DrawHorizontalRule(g, segRect.Left, segRect.Right - 1, segRect.Top, selected ? Theme.Ink : Theme.Rule);
                Theme.DrawHorizontalRule(g, segRect.Left, segRect.Right - 1, segRect.Bottom - 1, selected ? Theme.Ink : Theme.Rule);

                if (w >= 34)
                {
                    // Tiny paper pill behind CUT text for crisp readability over hatch lines
                    var labelRect = new Rectangle(segRect.X + (segRect.Width - 28) / 2, segRect.Y + (segRect.Height - 13) / 2, 28, 13);
                    using (var pill = new SolidBrush(Theme.Surface))
                    {
                        g.FillRectangle(pill, labelRect);
                    }
                    TextRenderer.DrawText(
                        g,
                        "CUT",
                        Theme.MonoSmall,
                        segRect,
                        Theme.Graphite,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                }
            }
        }

        // Outer crisp track left/right rails
        Theme.DrawVerticalRule(g, track.Left, track.Top, track.Bottom - 1, Theme.Ink);
        Theme.DrawVerticalRule(g, track.Right - 1, track.Top, track.Bottom - 1, Theme.Ink);

        // Razor cut lines (1px #1A1A1A vertical split lines; thickened on hover/drag)
        for (int i = 0; i < _state.Segments.Count - 1; i++)
        {
            int bx = TimeToX(_state.Segments[i].EndSeconds);
            bool activeCut = i == _hoveredBoundaryIndex || i == _draggingBoundaryIndex;
            if (activeCut)
            {
                using var handleBrush = new SolidBrush(Theme.Ink);
                g.FillRectangle(handleBrush, bx - 1, track.Top - 2, 3, track.Height + 4);
            }
            else
            {
                Theme.DrawVerticalRule(g, bx, track.Top, track.Bottom - 1, Theme.Ink);
            }
        }

        // Crisp vertical vermilion (#B84A39) playhead needle with sharp triangular top cap
        int px = TimeToX(_state.PlayheadSeconds);
        using (var needlePen = new Pen(Theme.Ink, 3f))
        {
            // 1px dark contrast halo along track for playhead readability over vermilion KEEP fills
            g.DrawLine(needlePen, px, track.Top, px, track.Bottom - 1);
        }
        using (var playheadPen = new Pen(Theme.Stamp, 1f))
        {
            g.DrawLine(playheadPen, px, 6, px, track.Bottom - 1);
        }

        // Sharp flat-top triangular playhead cap in ruler
        Point[] cap =
        {
            new(px - 5, 1),
            new(px + 5, 1),
            new(px + 5, 6),
            new(px, 12),
            new(px - 5, 6)
        };
        using (var capBrush = new SolidBrush(Theme.Stamp))
        {
            g.FillPolygon(capBrush, cap);
        }
        using (var capOutline = new Pen(Theme.Ink, 1f))
        {
            g.DrawPolygon(capOutline, cap);
        }
    }

    private static void DrawDiagonalCrossHatch(Graphics g, Rectangle rect, Color color)
    {
        var state = g.Save();
        g.SetClip(rect);
        using var pen = new Pen(color, 1f);
        const int spacing = 8;
        int span = rect.Height;

        for (int x = rect.Left - span; x < rect.Right + span; x += spacing)
        {
            g.DrawLine(pen, x, rect.Bottom, x + span, rect.Top);
            g.DrawLine(pen, x, rect.Top, x + span, rect.Bottom);
        }

        g.Restore(state);
    }
}
