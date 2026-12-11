using System.Drawing.Drawing2D;

namespace CameraFinder.App;

/// <summary>One line in a rounded box with an icon: what a page does and does not do, or a "most likely cause".</summary>
internal sealed class Banner : Control
{
    public string Icon { get; set; } = "shield";
    public Theme.Tone Tone { get; set; } = Theme.Tone.Ok;
    /// <summary>A bold first part ("Most likely cause:"), drawn before the text.</summary>
    public string? Lead { get; set; }

    public Banner()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 44;
        Dock = DockStyle.Top;
    }

    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using (var path = Theme.RoundedRect(box, 8))
        {
            using var b = new SolidBrush(Theme.Card);
            g.FillPath(b, path);
            using var p = new Pen(Theme.CardBorder);
            g.DrawPath(p, path);
        }
        SvgIcon.Draw(g, Icon, new RectangleF(16, (Height - 16) / 2f, 16, 16), Theme.ToneColors(Tone).Fore, 1.8f);
        int x = 42;
        var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        if (Lead is { Length: > 0 } lead)
        {
            int w = TextRenderer.MeasureText(g, lead, Theme.BodyStrong).Width;
            TextRenderer.DrawText(g, lead, Theme.BodyStrong, new Rectangle(x, 0, w, Height), Theme.Text, flags);
            x += w;
        }
        TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(x, 0, Width - x - 14, Height), Theme.Text, flags);
    }
}

/// <summary>Layout helpers for the design's pages: rows of equal tiles, a filter row with a note on the right.</summary>
internal static class Layout
{
    /// <summary>Equal columns, a gap between them, no outer margin.</summary>
    public static TableLayoutPanel Columns(int height, params Control[] cs)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Top, Height = height, ColumnCount = cs.Length, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
        for (int i = 0; i < cs.Length; i++) t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / cs.Length));
        t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < cs.Length; i++)
        {
            cs[i].Dock = DockStyle.Fill;
            cs[i].Margin = new Padding(i == 0 ? 0 : 7, 0, i == cs.Length - 1 ? 0 : 7, 0);
            t.Controls.Add(cs[i], i, 0);
        }
        return t;
    }

    /// <summary>A gap of this height (stacked with Dock = Top).</summary>
    public static Control Gap(int height) => new Panel { Dock = DockStyle.Top, Height = height };

    /// <summary>Stacks controls top to bottom in a panel (docking adds the last one first).</summary>
    public static void Stack(Control parent, params Control[] topToBottom)
    {
        for (int i = topToBottom.Length - 1; i >= 0; i--) parent.Controls.Add(topToBottom[i]);
    }

    /// <summary>A card holding a list that fills it.</summary>
    public static FluentCard ListCard(Control list)
    {
        var card = new FluentCard { Dock = DockStyle.Fill, RowCount = 1, Padding = new Padding(1) };
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        list.Dock = DockStyle.Fill;
        card.Controls.Add(list, 0, 0);
        return card;
    }

    /// <summary>A filter on the left and a quiet note on the right.</summary>
    public static TableLayoutPanel FilterRow(Control filter, Control? right = null)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Top, Height = 50, ColumnCount = 2, RowCount = 1, Padding = new Padding(0, 0, 0, 8) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filter.Dock = DockStyle.Fill;
        t.Controls.Add(filter, 0, 0);
        if (right != null) { right.Anchor = AnchorStyles.Right; t.Controls.Add(right, 1, 0); }
        return t;
    }
}
