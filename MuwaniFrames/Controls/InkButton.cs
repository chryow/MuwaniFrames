using System.Drawing;
using System.Windows.Forms;

namespace MuwaniFrames.Controls;

public enum InkButtonVariant
{
    Primary,    // Solid #1A1A1A fill, #F7F5F0 text — inverts on hover
    Secondary,  // #F7F5F0 fill, #1A1A1A text & 1px border — inverts on hover
    Stamp       // Solid #B84A39 vermilion accent — inverts on hover
}

/// <summary>
/// Strict Editorial E-Ink flat button with 0px sharp corners, DoubleBuffered painting,
/// and instant #1A1A1A / #F7F5F0 inversion on hover.
/// </summary>
public sealed class InkButton : Control
{
    private bool _hovered;
    private bool _pressed;
    private InkButtonVariant _variant = InkButtonVariant.Secondary;

    public InkButton()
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
        Font = Theme.MonoMediumBold;
        Size = new Size(110, 28);
    }

    public InkButtonVariant Variant
    {
        get => _variant;
        set
        {
            _variant = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Enabled)
        {
            _pressed = true;
            Invalidate();
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (_pressed)
        {
            _pressed = false;
            Invalidate();
        }
        base.OnMouseUp(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter))
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Paper);

        Color bg;
        Color fg;
        Color border;

        if (!Enabled)
        {
            bg = Theme.Surface;
            fg = Theme.Graphite;
            border = Theme.Rule;
        }
        else if (_variant == InkButtonVariant.Primary)
        {
            bool invert = _hovered && !_pressed;
            bg = invert ? Theme.Paper : Theme.Ink;
            fg = invert ? Theme.Ink : Theme.Paper;
            border = Theme.Ink;
        }
        else if (_variant == InkButtonVariant.Stamp)
        {
            bool invert = _hovered && !_pressed;
            bg = invert ? Theme.Paper : Theme.Stamp;
            fg = invert ? Theme.Stamp : Theme.Paper;
            border = Theme.Stamp;
        }
        else
        {
            bool invert = _hovered || _pressed;
            bg = invert ? Theme.Ink : Theme.Paper;
            fg = invert ? Theme.Paper : Theme.Ink;
            border = Theme.Ink;
        }

        using (var brush = new SolidBrush(bg))
        {
            g.FillRectangle(brush, ClientRectangle);
        }

        Theme.DrawSharpBorder(g, ClientRectangle, border);

        TextRenderer.DrawText(
            g,
            Text,
            Font,
            ClientRectangle,
            fg,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}
