using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace MuwaniFrames.Controls;

/// <summary>
/// Strict Editorial E-Ink flat horizontal slider for Blur Intensity (0.50 - 1.50).
/// </summary>
public sealed class InkSlider : Control
{
    private double _minimum = 0.5;
    private double _maximum = 1.5;
    private double _step = 0.05;
    private double _value = 1.0;
    private bool _dragging;

    public event EventHandler? ValueChanged;

    public InkSlider()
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
        Font = Theme.MonoRegular;
        Size = new Size(220, 24);
    }

    public double Minimum
    {
        get => _minimum;
        set { _minimum = value; Invalidate(); }
    }

    public double Maximum
    {
        get => _maximum;
        set { _maximum = value; Invalidate(); }
    }

    public double Step
    {
        get => _step;
        set { _step = Math.Max(0.01, value); }
    }

    public double Value
    {
        get => _value;
        set
        {
            double clamped = Math.Clamp(value, _minimum, _maximum);
            double snapped = Math.Round(clamped / _step) * _step;
            snapped = Math.Clamp(Math.Round(snapped, 2), _minimum, _maximum);
            if (Math.Abs(snapped - _value) > 0.0001)
            {
                _value = snapped;
                Invalidate();
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private Rectangle TrackRect => new(6, Height / 2 - 2, Math.Max(20, Width - 58), 4);

    private void UpdateFromMouseX(int x)
    {
        var track = TrackRect;
        double frac = Math.Clamp((x - track.Left) / (double)Math.Max(1, track.Width), 0.0, 1.0);
        Value = _minimum + frac * (_maximum - _minimum);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Enabled && e.Button == MouseButtons.Left)
        {
            _dragging = true;
            UpdateFromMouseX(e.X);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging && Enabled)
        {
            UpdateFromMouseX(e.X);
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _dragging = false;
        base.OnMouseUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Paper);

        var track = TrackRect;
        double frac = (_value - _minimum) / Math.Max(0.0001, _maximum - _minimum);
        int thumbX = track.Left + (int)Math.Round(frac * track.Width);

        // Background hairline track
        using (var bgBrush = new SolidBrush(Theme.Surface))
        {
            g.FillRectangle(bgBrush, track);
        }
        Theme.DrawSharpBorder(g, track, Theme.Rule);

        // Active fill bar
        int fillW = Math.Max(0, thumbX - track.Left);
        if (fillW > 0)
        {
            using var fillBrush = new SolidBrush(Enabled ? Theme.Ink : Theme.Graphite);
            g.FillRectangle(fillBrush, track.Left, track.Top, fillW, track.Height);
        }

        // Center tick (1.0 default marker)
        int midX = track.Left + track.Width / 2;
        Theme.DrawVerticalRule(g, midX, track.Top - 4, track.Bottom + 3, Theme.Rule);

        // Sharp 0px rectangular thumb
        var thumbRect = new Rectangle(thumbX - 4, Height / 2 - 7, 8, 14);
        using (var thumbBrush = new SolidBrush(Enabled ? (_dragging ? Theme.Stamp : Theme.Ink) : Theme.Graphite))
        {
            g.FillRectangle(thumbBrush, thumbRect);
        }

        // Right-aligned mono readout
        var valRect = new Rectangle(track.Right + 8, 0, Math.Max(1, Width - track.Right - 8), Height);
        string readout = _value.ToString("0.00", CultureInfo.InvariantCulture) + "x";
        TextRenderer.DrawText(
            g,
            readout,
            Theme.MonoBold,
            valRect,
            Enabled ? Theme.Ink : Theme.Graphite,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }
}
