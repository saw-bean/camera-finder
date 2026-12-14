using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CameraFinder.App;

/// <summary>
/// Windows 11 (Fluent) look for WinForms: follows the Windows light/dark setting and accent colour, uses Segoe UI
/// Variable, rounded "card" surfaces, Fluent buttons and a title bar that matches the window.
/// </summary>
internal static class Theme
{
    public static bool Dark { get; private set; }
    public static Color Background { get; private set; }   // window (Mica-like base)
    public static Color Card { get; private set; }         // raised surfaces
    public static Color CardBorder { get; private set; }
    public static Color Control { get; private set; }      // inputs and standard buttons
    public static Color ControlHover { get; private set; }
    public static Color ControlPressed { get; private set; }
    public static Color ControlBorder { get; private set; }
    public static Color Text { get; private set; }
    public static Color TextSecondary { get; private set; }
    public static Color TextDisabled { get; private set; }
    public static Color Accent { get; private set; }
    public static Color AccentHover { get; private set; }
    public static Color AccentPressed { get; private set; }
    public static Color OnAccent { get; private set; }     // text on accent fill
    public static Color CameraText { get; private set; }   // camera rows in the device list
    public static Color SelectedRow { get; private set; }  // list selection (accent tint)
    public static Color Nav { get; private set; }          // sidebar
    public static Color Good { get; private set; }         // status colours, readable on both themes
    public static Color Bad { get; private set; }
    public static Color Warn { get; private set; }

    public static Font Body { get; private set; } = SystemFonts.MessageBoxFont!;
    public static Font BodyStrong { get; private set; } = SystemFonts.MessageBoxFont!;
    public static Font Subtitle { get; private set; } = SystemFonts.MessageBoxFont!;
    public static Font Mono { get; private set; } = new("Consolas", 9F);
    /// <summary>Windows icon font (Segoe Fluent Icons on Windows 11, MDL2 Assets on 10), or null.</summary>
    public static Font? Icons { get; private set; }

    static Theme() => Load();

    /// <summary>"system", "light" or "dark" (Settings). Call <see cref="Load"/> after changing it.</summary>
    public static string Preference { get; set; } = "system";

    public static void Load()
    {
        // CAMERAFINDER_THEME=dark|light overrides everything (testing, screenshots); then the user's choice; then Windows.
        Dark = (Environment.GetEnvironmentVariable("CAMERAFINDER_THEME") ?? Preference).ToLowerInvariant() switch
        {
            "dark" => true,
            "light" => false,
            _ => ReadAppsUseDarkTheme(),
        };
        string family = FirstInstalled("Segoe UI Variable Text", "Segoe UI") ?? SystemFonts.MessageBoxFont!.FontFamily.Name;
        string display = FirstInstalled("Segoe UI Variable Display", "Segoe UI Semibold", "Segoe UI") ?? family;
        Body = new Font(family, 9.75F);
        BodyStrong = new Font(family, 9.75F, FontStyle.Bold);
        Subtitle = new Font(display, 11F, FontStyle.Bold);
        Mono = new Font(FirstInstalled("Cascadia Mono", "Consolas") ?? "Courier New", 9F);
        Icons = FirstInstalled("Segoe Fluent Icons", "Segoe MDL2 Assets") is { } icons ? new Font(icons, 10F) : null;

        // Engineering-tool look: a fixed blue accent (not the Windows accent colour) on charcoal or light grey.
        var accent = Color.FromArgb(0, 103, 192);
        if (Dark)
        {
            Background = Color.FromArgb(28, 30, 33);   // charcoal
            Card = Color.FromArgb(38, 41, 45);
            CardBorder = Color.FromArgb(54, 58, 64);
            Control = Color.FromArgb(50, 54, 60);
            ControlHover = Color.FromArgb(58, 63, 70);
            ControlPressed = Color.FromArgb(44, 48, 53);
            ControlBorder = Color.FromArgb(70, 75, 82);
            Text = Color.FromArgb(255, 255, 255);
            TextSecondary = Color.FromArgb(200, 200, 200);
            TextDisabled = Color.FromArgb(120, 120, 120);
            Accent = Lighten(accent, 0.35);   // a lighter blue reads better on dark surfaces
            CameraText = Lighten(accent, 0.6);
        }
        else
        {
            Background = Color.FromArgb(243, 243, 243);
            Card = Color.FromArgb(255, 255, 255);
            CardBorder = Color.FromArgb(229, 229, 229);
            Control = Color.FromArgb(251, 251, 251);
            ControlHover = Color.FromArgb(246, 246, 246);
            ControlPressed = Color.FromArgb(240, 240, 240);
            ControlBorder = Color.FromArgb(208, 208, 208);
            Text = Color.FromArgb(27, 27, 27);
            TextSecondary = Color.FromArgb(96, 96, 96);
            TextDisabled = Color.FromArgb(160, 160, 160);
            Accent = Luminance(accent) > 0.45 ? Darken(accent, 0.35) : accent; // keep white text readable
            CameraText = Luminance(accent) > 0.45 ? Darken(accent, 0.35) : accent;
        }
        AccentHover = Dark ? Darken(Accent, 0.1) : Lighten(Accent, 0.1);
        AccentPressed = Dark ? Darken(Accent, 0.2) : Lighten(Accent, 0.2);
        OnAccent = Luminance(Accent) > 0.5 ? Color.Black : Color.White;
        SelectedRow = Blend(Card, Accent, Dark ? 0.22 : 0.12);
        Nav = Dark ? Color.FromArgb(22, 24, 27) : Color.FromArgb(232, 235, 239);
        Good = Dark ? Color.FromArgb(108, 203, 95) : Color.FromArgb(15, 123, 15);
        Bad = Dark ? Color.FromArgb(255, 153, 164) : Color.FromArgb(196, 43, 28);
        Warn = Dark ? Color.FromArgb(252, 225, 0) : Color.FromArgb(157, 93, 0);
    }

    // ------------------------------------------------------------------ applying to controls

    /// <summary>Colours and fonts for a whole window. Call after the controls are created.</summary>
    public static void Apply(Form form)
    {
        form.BackColor = Background;
        form.ForeColor = Text;
        form.Font = Body;
        foreach (Control c in form.Controls) ApplyTo(c);
        if (form.IsHandleCreated) StyleTitleBar(form);
        else form.HandleCreated += (_, _) => StyleTitleBar(form);
    }

    public static void ApplyTo(Control c)
    {
        switch (c)
        {
            case FluentCard card:
                card.BackColor = Card;
                break;
            case SplitContainer split:
                split.BackColor = Background;
                split.Panel1.BackColor = split.Panel2.BackColor = Background;
                break;
            case FluentButton b:
                b.Invalidate();
                break;
            case ListView lv:
                lv.BackColor = Card;
                lv.ForeColor = Text;
                lv.BorderStyle = BorderStyle.None;
                Native(lv, () => SetWindowTheme(lv.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null));
                break;
            case TextBox tb when tb.ReadOnly && tb.Multiline:
                tb.BackColor = Card;
                tb.ForeColor = TextSecondary;
                tb.BorderStyle = BorderStyle.None;
                tb.Font = Mono;
                Native(tb, () => SetWindowTheme(tb.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null));
                break;
            case TextBox tb:
                tb.BackColor = Control;
                tb.ForeColor = Text;
                tb.BorderStyle = BorderStyle.FixedSingle;
                break;
            case ComboBox cb:
                cb.FlatStyle = FlatStyle.Standard; // keeps the Windows-drawn (and dark-themable) look
                if (Dark) { cb.BackColor = Control; cb.ForeColor = Text; }
                Native(cb, () => SetWindowTheme(cb.Handle, Dark ? "DarkMode_CFD" : "Explorer", null));
                break;
            case NumericUpDown n:
                n.BackColor = Control;
                n.ForeColor = Text;
                n.BorderStyle = BorderStyle.FixedSingle;
                break;
            case CheckBox chk:
                chk.ForeColor = Text;
                chk.BackColor = Color.Transparent;
                break;
            case Label l:
                l.ForeColor = l.Tag as string == "secondary" ? TextSecondary : Text;
                l.BackColor = Color.Transparent;
                break;
            case StatusStrip ss:
                ss.Renderer = new FlatStripRenderer();
                ss.BackColor = Background;
                ss.ForeColor = TextSecondary;
                ss.SizingGrip = false;
                foreach (ToolStripItem item in ss.Items)
                {
                    item.ForeColor = TextSecondary;
                    if (item is ToolStripStatusLabel { } sl) { sl.LinkColor = Accent; sl.ActiveLinkColor = AccentHover; sl.VisitedLinkColor = Accent; }
                }
                break;
            case FlowLayoutPanel or TableLayoutPanel or Panel:
                c.BackColor = c.Parent is FluentCard ? Card : c.Parent?.BackColor ?? Background;
                break;
        }
        foreach (Control child in c.Controls) ApplyTo(child);
    }

    private static void Native(Control c, Action action)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (c.IsHandleCreated) Try(action);
        else c.HandleCreated += (_, _) => Try(action);
        static void Try(Action a) { try { a(); } catch { /* older Windows: keep the default look */ } }
    }

    /// <summary>Title bar in the window's colours (Windows 11), dark title bar in dark mode (Windows 10 1809+).</summary>
    private static void StyleTitleBar(Form form)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            int dark = Dark ? 1 : 0;
            DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            int round = DWMWCP_ROUND;
            DwmSetWindowAttribute(form.Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            int caption = ColorTranslator.ToWin32(Background);
            DwmSetWindowAttribute(form.Handle, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
            int text = ColorTranslator.ToWin32(Text);
            DwmSetWindowAttribute(form.Handle, DWMWA_TEXT_COLOR, ref text, sizeof(int));
        }
        catch { /* not supported on this Windows version */ }
    }

    // ------------------------------------------------------------------ drawing helpers

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        if (d <= 0 || r.Width < d || r.Height < d) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
    private static Color Lighten(Color c, double t) =>
        Color.FromArgb((int)(c.R + (255 - c.R) * t), (int)(c.G + (255 - c.G) * t), (int)(c.B + (255 - c.B) * t));
    private static Color Blend(Color a, Color b, double t) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
    private static Color Darken(Color c, double t) =>
        Color.FromArgb((int)(c.R * (1 - t)), (int)(c.G * (1 - t)), (int)(c.B * (1 - t)));

    private static string? FirstInstalled(params string[] families)
    {
        foreach (var name in families)
        {
            try
            {
                using var f = new FontFamily(name);
                return f.Name;
            }
            catch (ArgumentException) { /* not installed */ }
        }
        return null;
    }

    private static bool ReadAppsUseDarkTheme()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    private static Color? ReadAccent()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
                return Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
        }
        catch { }
        return null;
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);
}

/// <summary>Rounded raised surface ("card") holding a group of controls.</summary>
internal sealed class FluentCard : TableLayoutPanel
{
    public FluentCard()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Padding = new Padding(12, 10, 12, 10);
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.RoundedRect(r, 8);
        using var fill = new SolidBrush(Theme.Card);
        using var border = new Pen(Theme.CardBorder);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(border, path);
    }
}

/// <summary>Fluent button: rounded, flat, accent-filled when <see cref="Primary"/>, with hover and pressed states.</summary>
internal sealed class FluentButton : Button
{
    private bool _hover, _pressed;

    public bool Primary { get; set; }

    public FluentButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowOnly;
        Padding = new Padding(10, 0, 10, 0);
        MinimumSize = new Size(80, 32);
        Margin = new Padding(3, 3, 3, 3);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Theme.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.RoundedRect(r, 4);

        Color fill, border, text;
        if (!Enabled)
        {
            fill = Primary ? Theme.CardBorder : Theme.Control;
            border = Theme.CardBorder;
            text = Theme.TextDisabled;
        }
        else if (Primary)
        {
            fill = _pressed ? Theme.AccentPressed : _hover ? Theme.AccentHover : Theme.Accent;
            border = fill;
            text = Theme.OnAccent;
        }
        else
        {
            fill = _pressed ? Theme.ControlPressed : _hover ? Theme.ControlHover : Theme.Control;
            border = Theme.ControlBorder;
            text = _pressed ? Theme.TextSecondary : Theme.Text;
        }
        using (var b = new SolidBrush(fill)) g.FillPath(b, path);
        using (var p = new Pen(border)) g.DrawPath(p, path);
        if (Focused && ShowFocusCues)
        {
            using var focus = Theme.RoundedRect(new RectangleF(1.5f, 1.5f, Width - 3.5f, Height - 3.5f), 3);
            using var fp = new Pen(Theme.Text, 1.5f);
            g.DrawPath(fp, focus);
        }
        TextRenderer.DrawText(g, Text, Primary ? Theme.BodyStrong : Font, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}

/// <summary>Status bar without the old gradient and border.</summary>
internal sealed class FlatStripRenderer : ToolStripProfessionalRenderer
{
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(Theme.Background);
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
}

/// <summary>
/// Device list drawn the Windows 11 way: no grid lines, padded text, a soft accent-tinted selection with an accent
/// pill on the left. Double-buffered so updates during a scan do not flicker.
/// </summary>
internal sealed class FluentListView : ListView
{
    /// <summary>Shown in the list when it has no rows ("No sites yet. Press New site…").</summary>
    public string? EmptyText { get; set; }

    private const int WM_PAINT = 0x000F;
    private const int LVM_GETHEADER = 0x101F;

    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            // Theme the header too, so the space right of the last column matches (it is white otherwise in dark mode).
            IntPtr header = SendMessage(Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero) SetWindowTheme(header, Theme.Dark ? "DarkMode_ItemsView" : "ItemsView", null);
        }
        catch { /* older Windows */ }
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != WM_PAINT || View != View.Details) return;
        // Windows draws column separator lines in the empty area below the last row; paint that area plain.
        int top = Items.Count > 0 ? Items[Items.Count - 1].Bounds.Bottom : HeaderHeight();
        if (top >= ClientSize.Height) return;
        using var g = CreateGraphics();
        using var bg = new SolidBrush(Theme.Card);
        g.FillRectangle(bg, 0, Math.Max(top, HeaderHeight()), ClientSize.Width, ClientSize.Height - top);
        if (Items.Count == 0 && EmptyText is { Length: > 0 } empty)
        {
            // An empty list says why, and what to do.
            var box = new Rectangle(16, Math.Max(top, HeaderHeight()) + 18, ClientSize.Width - 32, Math.Max(60, ClientSize.Height - top - 36));
            TextRenderer.DrawText(g, empty, Theme.Body, box, Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    private int HeaderHeight() => Items.Count > 0 ? Items[TopItem?.Index ?? 0].Bounds.Top : (int)(Font.Height * 2);

    public FluentListView()
    {
        DoubleBuffered = true;
        OwnerDraw = true;
        View = View.Details;
        FullRowSelect = true;
        GridLines = false;
        HeaderStyle = ColumnHeaderStyle.Clickable;
    }

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        using (var bg = new SolidBrush(Theme.Card)) e.Graphics.FillRectangle(bg, e.Bounds);
        using (var line = new Pen(Theme.CardBorder)) e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var text = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text, Theme.Body, text, Theme.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }

    protected override void OnDrawItem(DrawListViewItemEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new SolidBrush(Theme.Card)) g.FillRectangle(bg, e.Bounds);
        if (!e.Item.Selected) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var r = new RectangleF(e.Bounds.X + 2, e.Bounds.Y + 1, e.Bounds.Width - 4, e.Bounds.Height - 2);
        using (var path = Theme.RoundedRect(r, 4))
        using (var sel = new SolidBrush(Theme.SelectedRow)) g.FillPath(sel, path);
        var pill = new RectangleF(e.Bounds.X + 2, e.Bounds.Y + e.Bounds.Height * 0.25f, 3, e.Bounds.Height * 0.5f);
        using (var pp = Theme.RoundedRect(pill, 1.5f))
        using (var accent = new SolidBrush(Theme.Accent)) g.FillPath(accent, pp);
    }

    /// <summary>Column whose text takes the item's colour (e.g. "Camera" in accent); other cells use the normal text colour.</summary>
    public int HighlightColumn { get; set; } = -1;

    /// <summary>Column that starts with a tick box and a status dot (the device list's Name), or -1.</summary>
    public int TickColumn { get; set; } = -1;
    /// <summary>Is the row ticked (its box drawn checked)?</summary>
    public Func<ListViewItem, bool>? Ticked { get; set; }
    /// <summary>The colour of the row's status dot, or null for none.</summary>
    public Func<ListViewItem, Color?>? Dot { get; set; }
    /// <summary>Columns drawn in the secondary text colour (less important, less noise).</summary>
    public HashSet<int> MutedColumns { get; set; } = new();

    private const int TickBox = 16, TickLead = 8, DotSize = 8;

    /// <summary>Was the click on a row's tick box?</summary>
    public bool TickHit(Point p)
    {
        if (TickColumn < 0 || GetItemAt(p.X, p.Y) is not { } item || TickColumn >= item.SubItems.Count) return false;
        var cell = item.SubItems[TickColumn].Bounds;
        return p.X >= cell.X && p.X <= cell.X + TickLead + TickBox + 6;
    }

    private void DrawLead(Graphics g, ListViewItem item, Rectangle cell, ref Rectangle text)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int y = cell.Y + (cell.Height - TickBox) / 2;
        var box = new RectangleF(cell.X + TickLead, y, TickBox, TickBox);
        bool on = Ticked?.Invoke(item) == true;
        using (var path = Theme.RoundedRect(box, 3))
        {
            if (on) { using var fill = new SolidBrush(Theme.Accent); g.FillPath(fill, path); }
            using var border = new Pen(on ? Theme.Accent : Theme.TextSecondary, 1.2f);
            g.DrawPath(border, path);
        }
        if (on)
        {
            using var check = new Pen(Theme.Dark ? Color.FromArgb(13, 20, 32) : Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLines(check, new[] { new PointF(box.X + 3.5f, box.Y + 8.5f), new PointF(box.X + 6.8f, box.Y + 11.6f), new PointF(box.X + 12.5f, box.Y + 4.8f) });
        }
        int x = (int)box.Right + 10;
        if (Dot?.Invoke(item) is { } dot)
        {
            using var b = new SolidBrush(dot);
            g.FillEllipse(b, x, cell.Y + (cell.Height - DotSize) / 2f, DotSize, DotSize);
        }
        x += DotSize + 6;
        text = new Rectangle(x, cell.Y, Math.Max(0, cell.Right - x - 2), cell.Height);
    }

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        if (e.Item is null || e.SubItem is null) return;
        bool highlight = e.ColumnIndex == HighlightColumn && !e.Item.ForeColor.IsEmpty && e.Item.ForeColor != Theme.Text;
        var color = highlight ? e.Item.ForeColor : Theme.Text;
        if (MutedColumns.Contains(e.ColumnIndex)) color = Theme.TextSecondary;
        if (!e.Item.UseItemStyleForSubItems && e.SubItem.Tag is Color own) color = own; // e.g. the Status column
        var r = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 10), e.Bounds.Height);
        if (e.ColumnIndex == TickColumn) DrawLead(e.Graphics, e.Item, e.Bounds, ref r);
        TextRenderer.DrawText(e.Graphics, e.SubItem.Text, highlight ? Theme.BodyStrong : Font, r, color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}
