namespace CameraFinder.App;

/// <summary>Help (F1): short tricks for the usual problems on site.</summary>
internal sealed class TipsWindow : Form
{
    private static TipsWindow? _open;

    private const string Tricks =
        "Device not found?\r\n   Make sure the laptop's cable is in the same switch or VLAN, then Scan (F5). Isolated mode (Network) reaches devices in any address range.\r\n\r\n" +
        "Know its address but the scan does not list it?\r\n   Device Manager → Add by IP.\r\n\r\n" +
        "A device shows \"no IP\"?\r\n   It is asking for an address: click it (or right-click → Give it an address).\r\n\r\n" +
        "The camera's web page asks for a plugin (webplugin.exe…)?\r\n   Use the device's Live view tab, or its Health tab → Compatibility mode.\r\n\r\n" +
        "Live view says \"needs login\"?\r\n   Press Log in on the device's page: the same user name and password as its web page.\r\n\r\n" +
        "Wrong time on recordings?\r\n   On the device's page: More → Set the camera's clock, best to a time server (most recorders are one). " +
        "Several cameras: tick them in Device Manager (Ctrl-click) → Sync time.\r\n\r\n" +
        "Video smears or freezes?\r\n   The device's Health tab shows the switch port: errors there mean a bad cable or port. A link at 10 or 100 Mbit/s usually means a bad termination.\r\n\r\n" +
        "Two devices with the same IP (conflict)?\r\n   Network → Diagnosis names both MAC addresses. Give one another address: right-click it → Camera → Change IP address.\r\n\r\n" +
        "Camera not recording?\r\n   Open the recorder: its Channels tab shows every channel that is not recorded.\r\n\r\n" +
        "Lost a camera's password?\r\n   Use the maker's reset (button or tool). Camera Finder never tries to guess passwords.\r\n\r\n" +
        "Shortcuts\r\n   F5 scan · Ctrl+F search the list · Enter open the device · Backspace or Esc back to the list · F1 these tips.";

    public static void ShowFor(Form owner)
    {
        if (_open is { IsDisposed: false }) { _open.Activate(); return; }
        _open = new TipsWindow { Icon = owner.Icon };
        _open.Show(owner);
    }

    private TipsWindow()
    {
        Text = "Camera Finder - tips for the site";
        Width = 760;
        Height = 640;
        MinimumSize = new Size(520, 400);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Font = Theme.Body;
        Padding = new Padding(18, 14, 18, 14);
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        Controls.Add(new TextBox
        {
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, Text = Tricks, WordWrap = true,
            ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, TabStop = false,
        });
        Theme.Apply(this);
    }
}
