using System.Drawing;
using System.Windows.Forms;

namespace MuwaniFrames.Controls;

/// <summary>
/// Strict Editorial E-Ink flat segmented or stacked selector with sharp 0px borders.
/// </summary>
public sealed class InkOptionGroup : Control
{
    private readonly List<string> _items = new();
    private int _selectedIndex;
    private int _hoveredIndex = -1;
    private bool _vertical;

    public event EventHandler? SelectedIndexChanged;

    public InkOptionGroup()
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
        BackColor = Theme.Paper;
    }

    public bool Vertical
    {
        get => _vertical;
        set
        {
            _vertical = value;
            Invalidate();
        }
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (value < 0 || value >= _items.Count || value == _selectedIndex)
            {
                return;
            }
            _selectedIndex = value;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void SetItems(params string[] items)
    {
        _items.Clear();
        _items.AddRange(items);
        if (_selectedIndex >= _items.Count)
        {
            _selectedIndex = 0;
        }
        Invalidate();
    }

    private Rectangle GetItemRect(int index)
    {
        if (_items.Count == 0)
        {
            return Rectangle.Empty;
        }

        if (_vertical)
        {
            int h = Math.Max(1, Height / _items.Count);
            int y = index * h;
            int itemH = index == _items.Count - 1 ? Height - y : h;
            return new Rectangle(0, y, Width, itemH);
        }
        else
        {
            int w = Math.Max(1, Width / _items.Count);
            int x = index * w;
            int itemW = index == _items.Count - 1 ? Width - x : w;
            return new Rectangle(x, 0, itemW, Height);
        }
    }

    private int HitTest(Point pt)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (GetItemRect(i).Contains(pt))
            {
                return i;
            }
        }
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int idx = Enabled ? HitTest(e.Location) : -1;
        if (idx != _hoveredIndex)
        {
            _hoveredIndex = idx;
            Invalidate();
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoveredIndex = -1;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (Enabled && e.Button == MouseButtons.Left)
        {
            int idx = HitTest(e.Location);
            if (idx >= 0)
            {
                SelectedIndex = idx;
            }
        }
        base.OnMouseDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Paper);

        for (int i = 0; i < _items.Count; i++)
        {
            var rect = GetItemRect(i);
            bool selected = i == _selectedIndex;
            bool hovered = i == _hoveredIndex && Enabled;

            Color bg;
            Color fg;
            if (!Enabled)
            {
                bg = selected ? Theme.Rule : Theme.Surface;
                fg = Theme.Graphite;
            }
            else if (selected)
            {
                bg = Theme.Ink;
                fg = Theme.Paper;
            }
            else if (hovered)
            {
                bg = Theme.Surface;
                fg = Theme.Ink;
            }
            else
            {
                bg = Theme.Paper;
                fg = Theme.Ink;
            }

            using (var brush = new SolidBrush(bg))
            {
                g.FillRectangle(brush, rect);
            }

            // Sharp vermilion left tick on selected vertical row for editorial clarity
            if (selected && _vertical && Enabled)
            {
                using var accent = new SolidBrush(Theme.Stamp);
                g.FillRectangle(accent, rect.X, rect.Y, 3, rect.Height);
            }

            if (i > 0)
            {
                if (_vertical)
                {
                    Theme.DrawHorizontalRule(g, rect.Left, rect.Right - 1, rect.Top, Theme.Rule);
                }
                else
                {
                    Theme.DrawVerticalRule(g, rect.Left, rect.Top, rect.Bottom - 1, Theme.Rule);
                }
            }

            var textRect = _vertical
                ? new Rectangle(rect.X + 8, rect.Y, Math.Max(1, rect.Width - 12), rect.Height)
                : rect;

            var flags = _vertical
                ? TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
                : TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;

            TextRenderer.DrawText(
                g,
                _items[i],
                selected ? Theme.MonoBold : Font,
                textRect,
                fg,
                flags);
        }

        Theme.DrawSharpBorder(g, ClientRectangle, Enabled ? Theme.Ink : Theme.Rule);
    }
}
