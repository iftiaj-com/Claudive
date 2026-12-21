using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Claudive.Core;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Claudive.App;

/// <summary>The app icon, drawn in code so no image file has to ship.</summary>
public static class AppIcon
{
    private static Drawing.Icon? _icon;

    public static Drawing.Icon Icon => _icon ??= Build();

    private static Drawing.Icon Build()
    {
        using var bmp = new Drawing.Bitmap(64, 64);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            using var back = new Drawing.SolidBrush(Drawing.Color.FromArgb(0xD9, 0x77, 0x57));
            g.FillEllipse(back, 2, 2, 60, 60);
            // A downward chevron: the "dive".
            using var pen = new Drawing.Pen(Drawing.Color.White, 7)
            {
                StartCap = Drawing.Drawing2D.LineCap.Round,
                EndCap = Drawing.Drawing2D.LineCap.Round,
                LineJoin = Drawing.Drawing2D.LineJoin.Round,
            };
            g.DrawLines(pen, [new Drawing.Point(19, 22), new Drawing.Point(32, 36), new Drawing.Point(45, 22)]);
            g.DrawLines(pen, [new Drawing.Point(19, 34), new Drawing.Point(32, 48), new Drawing.Point(45, 34)]);
        }
        return Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    public static ImageSource ImageSource =>
        Imaging.CreateBitmapSourceFromHIcon(Icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
}

/// <summary>The icon by the clock, with a small menu.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;

    public event Action? ShowRequested;
    public event Action? SettingsRequested;
    public event Action? QuitRequested;
    public event Action<string>? VoiceModeChosen;
    public event Action? PinToggled;

    private readonly AppSettings _settings;

    public TrayIcon(AppSettings settings)
    {
        _settings = settings;
        _icon = new WinForms.NotifyIcon { Icon = AppIcon.Icon, Text = "Claudive", Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) ShowRequested?.Invoke(); };
        _icon.ContextMenuStrip = new WinForms.ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            BackColor = DarkMenuRenderer.Raised,
            ForeColor = DarkMenuRenderer.Ink,
            Font = new System.Drawing.Font("Segoe UI", 9.75f),
            ShowImageMargin = true,
            Padding = new WinForms.Padding(0, 4, 0, 4),
        };
        _icon.ContextMenuStrip.Opening += (_, _) => Rebuild();
        Rebuild();
    }

    /// <summary>Opens the tray menu at a screen point, for the self-test's pictures.</summary>
    internal WinForms.ContextMenuStrip ShowMenuAt(Drawing.Point p)
    {
        Rebuild();
        _icon.ContextMenuStrip!.Show(p);
        return _icon.ContextMenuStrip;
    }

    private void Rebuild()
    {
        var menu = _icon.ContextMenuStrip!;
        menu.Items.Clear();
        menu.Items.Add("Show Claudive", null, (_, _) => ShowRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());

        var voice = new WinForms.ToolStripMenuItem("Voice");
        foreach (var (mode, label) in new[] { ("push", $"Push to talk ({Keys.Short(_settings.PushToTalkKey)})"), ("wake", "Wake word"), ("continuous", "Continuous"), ("off", "Off") })
        {
            var item = new WinForms.ToolStripMenuItem(label) { Checked = _settings.VoiceMode == mode, ForeColor = DarkMenuRenderer.Ink };
            item.Click += (_, _) => VoiceModeChosen?.Invoke(mode);
            voice.DropDownItems.Add(item);
        }
        voice.DropDown.BackColor = DarkMenuRenderer.Raised;
        voice.DropDown.ForeColor = DarkMenuRenderer.Ink;
        voice.DropDown.Padding = new WinForms.Padding(0, 4, 0, 4);
        menu.Items.Add(voice);

        var pin = new WinForms.ToolStripMenuItem("Always on top") { Checked = _settings.AlwaysOnTop };
        pin.Click += (_, _) => PinToggled?.Invoke();
        menu.Items.Add(pin);

        menu.Items.Add("Settings…", null, (_, _) => SettingsRequested?.Invoke());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => QuitRequested?.Invoke());
    }

    public void Dispose()
    {
        _icon.ContextMenuStrip?.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
    }
}

/// <summary>Draws the tray menu in the app's colors: dark panel, soft highlight, orange check marks.</summary>
internal sealed class DarkMenuRenderer : WinForms.ToolStripProfessionalRenderer
{
    public static readonly System.Drawing.Color Ink = System.Drawing.Color.FromArgb(0xF5, 0xF4, 0xEF);
    public static readonly System.Drawing.Color Muted = System.Drawing.Color.FromArgb(0xA8, 0xA6, 0x9E);
    public static readonly System.Drawing.Color Accent = System.Drawing.Color.FromArgb(0xD9, 0x77, 0x57);
    public static readonly System.Drawing.Color Raised = System.Drawing.Color.FromArgb(0x26, 0x25, 0x22);
    private static readonly System.Drawing.Color Hover = System.Drawing.Color.FromArgb(0x3A, 0x39, 0x36);
    private static readonly System.Drawing.Color Line = System.Drawing.Color.FromArgb(0x4A, 0x49, 0x46);

    public DarkMenuRenderer() : base(new Colors()) { RoundedEdges = false; }

    protected override void OnRenderMenuItemBackground(WinForms.ToolStripItemRenderEventArgs e)
    {
        var r = new System.Drawing.Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
        using var back = new System.Drawing.SolidBrush(e.Item.Selected && e.Item.Enabled ? Hover : Raised);
        e.Graphics.FillRectangle(new System.Drawing.SolidBrush(Raised), new System.Drawing.Rectangle(System.Drawing.Point.Empty, e.Item.Size));
        e.Graphics.FillRectangle(back, r);
    }

    protected override void OnRenderItemText(WinForms.ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Ink : Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(WinForms.ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Muted;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(WinForms.ToolStripItemImageRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var r = e.ImageRectangle;
        using var pen = new System.Drawing.Pen(Accent, 2f);
        g.DrawLines(pen, [
            new System.Drawing.PointF(r.Left + r.Width * 0.18f, r.Top + r.Height * 0.52f),
            new System.Drawing.PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.76f),
            new System.Drawing.PointF(r.Left + r.Width * 0.84f, r.Top + r.Height * 0.26f)]);
    }

    protected override void OnRenderSeparator(WinForms.ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new System.Drawing.Pen(Line);
        e.Graphics.FillRectangle(new System.Drawing.SolidBrush(Raised), new System.Drawing.Rectangle(System.Drawing.Point.Empty, e.Item.Size));
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    private sealed class Colors : WinForms.ProfessionalColorTable
    {
        public override System.Drawing.Color ToolStripDropDownBackground => Raised;
        public override System.Drawing.Color ImageMarginGradientBegin => Raised;
        public override System.Drawing.Color ImageMarginGradientMiddle => Raised;
        public override System.Drawing.Color ImageMarginGradientEnd => Raised;
        public override System.Drawing.Color MenuBorder => Line;
        public override System.Drawing.Color MenuItemBorder => Hover;
        public override System.Drawing.Color MenuItemSelected => Hover;
        public override System.Drawing.Color CheckBackground => Raised;
        public override System.Drawing.Color CheckSelectedBackground => Hover;
        public override System.Drawing.Color CheckPressedBackground => Hover;
        public override System.Drawing.Color SeparatorDark => Line;
        public override System.Drawing.Color SeparatorLight => Raised;
    }
}
