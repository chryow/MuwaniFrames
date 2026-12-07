using System.Drawing;
using System.Drawing.Text;

namespace MuwaniFrames;

/// <summary>
/// Strict Editorial E-Ink Design System:
/// Zero gradients, zero drop shadows, zero rounded corners (0px sharp geometry everywhere).
/// </summary>
public static class Theme
{
    // Strict Editorial E-Ink Palette
    public static readonly Color Paper = ColorTranslator.FromHtml("#F7F5F0");
    public static readonly Color Surface = ColorTranslator.FromHtml("#EFECE6");
    public static readonly Color Ink = ColorTranslator.FromHtml("#1A1A1A");
    public static readonly Color Graphite = ColorTranslator.FromHtml("#6B6A65");
    public static readonly Color Rule = ColorTranslator.FromHtml("#D4D0C8");
    public static readonly Color Stamp = ColorTranslator.FromHtml("#B84A39");

    // Typography — Masthead & Section Headers: Georgia Bold 11-13pt
    public static readonly Font MastheadTitleFont = new("Georgia", 13f, FontStyle.Bold);
    public static readonly Font SectionHeaderFont = new("Georgia", 11f, FontStyle.Bold);

    // Typography — Timecodes, Bitrates, Sliders, Ledger, Buttons, Footer: Cascadia Mono (fallback Consolas) 8.5-9pt
    private static readonly string MonoFamilyName = ResolveMonoFamily();

    public static readonly Font MonoRegular = new(MonoFamilyName, 8.5f, FontStyle.Regular);
    public static readonly Font MonoBold = new(MonoFamilyName, 8.5f, FontStyle.Bold);
    public static readonly Font MonoMedium = new(MonoFamilyName, 9f, FontStyle.Regular);
    public static readonly Font MonoMediumBold = new(MonoFamilyName, 9f, FontStyle.Bold);
    public static readonly Font MonoSmall = new(MonoFamilyName, 8f, FontStyle.Regular);

    private static string ResolveMonoFamily()
    {
        try
        {
            using var fonts = new InstalledFontCollection();
            foreach (var family in fonts.Families)
            {
                if (family.Name.Equals("Cascadia Mono", StringComparison.OrdinalIgnoreCase))
                {
                    return "Cascadia Mono";
                }
            }
        }
        catch
        {
            // Fallback cleanly on headless or non-Windows environments
        }

        return "Consolas";
    }

    /// <summary>
    /// Draws a strict 0px sharp 1px border inside the target rectangle.
    /// </summary>
    public static void DrawSharpBorder(Graphics g, Rectangle rect, Color color)
    {
        using var pen = new Pen(color, 1f);
        g.DrawRectangle(pen, rect.X, rect.Y, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1));
    }

    public static void DrawHorizontalRule(Graphics g, int x1, int x2, int y, Color color)
    {
        using var pen = new Pen(color, 1f);
        g.DrawLine(pen, x1, y, x2, y);
    }

    public static void DrawVerticalRule(Graphics g, int x, int y1, int y2, Color color)
    {
        using var pen = new Pen(color, 1f);
        g.DrawLine(pen, x, y1, x, y2);
    }
}
