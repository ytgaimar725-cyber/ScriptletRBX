using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ScriptletRBX;

public static class RobloxWindowHelper
{
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    public static bool TryGetForegroundRobloxRect(out Rectangle bounds)
    {
        bounds = Rectangle.Empty;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;

        GetWindowThreadProcessId(fg, out uint pid);
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            if (!proc.ProcessName.Equals("RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        catch { return false; }

        if (!GetWindowRect(fg, out RECT r)) return false;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w < 100 || h < 100) return false;
        bounds = new Rectangle(r.Left, r.Top, w, h);
        return true;
    }

    public static bool TryGetAnyRobloxRect(out Rectangle bounds)
    {
        if (TryGetForegroundRobloxRect(out bounds)) return true;
        foreach (var p in Process.GetProcessesByName("RobloxPlayerBeta"))
        {
            if (p.MainWindowHandle != IntPtr.Zero && GetWindowRect(p.MainWindowHandle, out RECT r))
            {
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w >= 100 && h >= 100)
                {
                    bounds = new Rectangle(r.Left, r.Top, w, h);
                    return true;
                }
            }
        }
        bounds = Rectangle.Empty;
        return false;
    }

    public static string? CaptureRobloxScreenshot(string gameName)
    {
        if (!TryGetAnyRobloxRect(out var rect)) return null;
        var safeName = string.Concat((string.IsNullOrWhiteSpace(gameName) ? "Roblox" : gameName)
            .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "Roblox";

        var dir = Path.Combine(RobloxEnvironment.CapturesRoot, safeName);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png");

        using var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(rect.Left, rect.Top, 0, 0, rect.Size, CopyPixelOperation.SourceCopy);
        bmp.Save(file, ImageFormat.Png);
        return file;
    }
}

public abstract class ClickThroughOverlayBase : Form
{
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW  = 0x00000080;
    private const int WS_EX_LAYERED     = 0x00080000;
    private const int WS_EX_NOACTIVATE  = 0x08000000;

    protected ClickThroughOverlayBase()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }
}

/* ── 1. Mini Telemetry HUD Overlay ── */
public sealed class HudOverlayForm : ClickThroughOverlayBase
{
    private readonly Label _lbl = new();

    public HudOverlayForm()
    {
        BackColor = Color.FromArgb(12, 14, 24);
        Opacity = 0.88;
        Size = new Size(300, 32);

        _lbl.Dock = DockStyle.Fill;
        _lbl.TextAlign = ContentAlignment.MiddleCenter;
        _lbl.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        _lbl.ForeColor = Color.FromArgb(232, 236, 255);
        _lbl.Text = "⚡ Scriptlet RBX · Ready";
        Controls.Add(_lbl);

        Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(157, 92, 255), 1);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        };
    }

    public void UpdateText(string region, string timer, long ramMb)
    {
        if (InvokeRequired) { BeginInvoke(() => UpdateText(region, timer, ramMb)); return; }
        var shortReg = region.Length > 24 ? region[..24] + "…" : region;
        _lbl.Text = $"⚡ {shortReg}  |  {timer}  |  {ramMb} MB";
    }

    public void SyncToRect(Rectangle robloxRect, bool enabled)
    {
        if (!enabled) { if (Visible) Hide(); return; }
        Location = new Point(robloxRect.Right - Width - 16, robloxRect.Top + 44);
        if (!Visible) Show();
    }
}

/* ── 2. Custom Center Crosshair Overlay ── */
public sealed class CrosshairOverlayForm : ClickThroughOverlayBase
{
    private string _style = "CrossDot";
    private Color _color = Color.FromArgb(0, 229, 255);
    private int _armSize = 10;
    private int _thickness = 2;
    private int _gap = 3;

    public CrosshairOverlayForm()
    {
        BackColor = Color.Magenta;
        TransparencyKey = Color.Magenta;
        DoubleBuffered = true;
        Size = new Size(64, 64);
    }

    public void Configure(string style, string hex, int size, int thickness, int gap)
    {
        _style = style;
        try { _color = ColorTranslator.FromHtml(hex); } catch { _color = Color.Cyan; }
        _armSize = Math.Clamp(size, 2, 24);
        _thickness = Math.Clamp(thickness, 1, 6);
        _gap = Math.Clamp(gap, 0, 12);
        Invalidate();
    }

    public void SyncToRect(Rectangle robloxRect, bool enabled)
    {
        if (!enabled) { if (Visible) Hide(); return; }
        int cx = robloxRect.Left + (robloxRect.Width / 2) - (Width / 2);
        int cy = robloxRect.Top + (robloxRect.Height / 2) - (Height / 2);
        Location = new Point(cx, cy);
        if (!Visible) Show();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int cx = Width / 2, cy = Height / 2;

        using var brush = new SolidBrush(_color);
        using var pen = new Pen(_color, _thickness);

        if (_style is "Dot" or "CrossDot")
        {
            int d = Math.Max(2, _thickness + 1);
            g.FillRectangle(brush, cx - d / 2, cy - d / 2, d, d);
        }

        if (_style is "Cross" or "CrossDot")
        {
            g.DrawLine(pen, cx - _gap - _armSize, cy, cx - _gap, cy);
            g.DrawLine(pen, cx + _gap, cy, cx + _gap + _armSize, cy);
            g.DrawLine(pen, cx, cy - _gap - _armSize, cx, cy - _gap);
            g.DrawLine(pen, cx, cy + _gap, cx, cy + _gap + _armSize);
        }

        if (_style == "Ring")
        {
            int r = _armSize;
            g.DrawEllipse(pen, cx - r, cy - r, r * 2, r * 2);
            g.FillRectangle(brush, cx - 1, cy - 1, 2, 2);
        }
    }
}

/* ── 3. Night Dimmer Tint Overlay ── */
public sealed class DimmerOverlayForm : ClickThroughOverlayBase
{
    public DimmerOverlayForm()
    {
        BackColor = Color.Black;
        Opacity = 0.35;
    }

    public void Configure(int opacityPct, bool warmTint)
    {
        BackColor = warmTint ? Color.FromArgb(40, 18, 0) : Color.Black;
        Opacity = Math.Clamp(opacityPct, 5, 75) / 100.0;
    }

    public void SyncToRect(Rectangle robloxRect, bool enabled)
    {
        if (!enabled) { if (Visible) Hide(); return; }
        Bounds = robloxRect;
        if (!Visible) Show();
    }
}

/* ── 4. Global Hotkey Manager ── */
public sealed class HotkeyManager : NativeWindow, IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT   = 0x0001;
    public const uint MOD_CTRL  = 0x0002;
    public const uint MOD_SHIFT = 0x0004;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Dictionary<int, Action> _handlers = new();
    private int _nextId = 1;

    public HotkeyManager() => CreateHandle(new CreateParams());

    public void Register(uint modifiers, Keys key, Action onPressed)
    {
        int id = _nextId++;
        if (RegisterHotKey(Handle, id, modifiers, (uint)key))
            _handlers[id] = onPressed;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && _handlers.TryGetValue(m.WParam.ToInt32(), out var act))
            act();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        foreach (var id in _handlers.Keys) UnregisterHotKey(Handle, id);
        _handlers.Clear();
        DestroyHandle();
    }
}
