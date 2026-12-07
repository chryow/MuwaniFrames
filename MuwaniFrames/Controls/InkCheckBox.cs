using System.Drawing;
using System.Windows.Forms;

namespace MuwaniFrames.Controls;

/// <summary>
/// Strict Editorial E-Ink sharp square checkbox.
/// </summary>
public sealed class InkCheckBox : Control
{
    private bool _checked;
    private bool _hovered;

    public event EventHandler? CheckedChanged;

    public InkCheckBox()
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
        Size = new Size(260, 22);
    }

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked != value)
            {
                _checked = value;
                Invalidate();
                CheckedChanged?.Invoke(this, EventArgs.Empty);
            }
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
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnClick(EventArgs e)
    {
        if (Enabled)
        {
            Checked = !Checked;
        }
        base.OnClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Paper);

        var box = new Rectangle(0, (Height - 14) / 2, 14, 14);
        using (var bg = new SolidBrush(_checked ? (Enabled ? Theme.Ink : Theme.Graphite) : (_hovered ? Theme.Surface : Theme.Paper)))
        {
            g.FillRectangle(bg, box);
        }
        Theme.DrawSharpBorder(g, box, Enabled ? Theme.Ink : Theme.Rule);

        if (_checked)
        {
            using var inner = new SolidBrush(Theme.Stamp);
            g.FillRectangle(inner, box.X + 3, box.Y + 3, 8, 8);
        }

        var textRect = new Rectangle(22, 0, Math.Max(1, Width - 22), Height);
        TextRenderer.DrawText(
            g,
            Text,
            _checked ? Theme.MonoBold : Font,
            textRect,
            Enabled ? Theme.Ink : Theme.Graphite,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}
