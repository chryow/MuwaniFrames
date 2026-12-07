using System.Drawing;
using System.Windows.Forms;

namespace MuwaniFrames.Controls;

/// <summary>
/// Strict Editorial E-Ink flat progress bar with 0px corners, solid ink/stamp fill, and mono status text.
/// </summary>
public sealed class InkProgressBar : Control
{
    private double _percent;
    private string _statusText = "READY — IDLE";
    private bool _isActive;

    public InkProgressBar()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        DoubleBuffered = true;
        Font = Theme.MonoRegular;
        Size = new Size(500, 26);
    }

    public double Percent
    {
        get => _percent;
        set
        {
            _percent = Math.Clamp(value, 0, 100);
            Invalidate();
        }
    }

    public string StatusText
    {
        get => _statusText;
        set
        {
            _statusText = value ?? string.Empty;
            Invalidate();
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set
        {
            _isActive = value;
            Invalidate();
        }
    }

    public void ResetIdle(string message = "READY — IDLE")
    {
        _percent = 0;
        _isActive = false;
        _statusText = message;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Surface);

        int fillWidth = (int)Math.Round((_percent / 100.0) * Math.Max(0, Width - 2));
        if (fillWidth > 0)
        {
            using var fillBrush = new SolidBrush(_isActive ? Theme.Ink : Theme.Rule);
            g.FillRectangle(fillBrush, 1, 1, fillWidth, Math.Max(0, Height - 2));

            // Sharp 3px vermilion leading edge stamp while actively rendering
            if (_isActive && fillWidth >= 3 && _percent < 100)
            {
                using var stampBrush = new SolidBrush(Theme.Stamp);
                g.FillRectangle(stampBrush, fillWidth - 2, 1, 3, Math.Max(0, Height - 2));
            }
        }

        Theme.DrawSharpBorder(g, ClientRectangle, _isActive ? Theme.Ink : Theme.Rule);

        // Draw crisp split-contrast text so it remains perfectly readable over both filled & unfilled regions
        var textRect = new Rectangle(8, 0, Math.Max(1, Width - 16), Height);
        var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;

        var state = g.Save();
        g.SetClip(new Rectangle(1, 1, Math.Max(0, fillWidth), Math.Max(0, Height - 2)));
        TextRenderer.DrawText(g, _statusText, Theme.MonoBold, textRect, _isActive ? Theme.Paper : Theme.Ink, flags);
        g.Restore(state);

        state = g.Save();
        g.SetClip(new Rectangle(1 + fillWidth, 1, Math.Max(0, Width - 2 - fillWidth), Math.Max(0, Height - 2)));
        TextRenderer.DrawText(g, _statusText, Theme.MonoRegular, textRect, Theme.Ink, flags);
        g.Restore(state);
    }
}
