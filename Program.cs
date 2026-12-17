using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScriptletRBX;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.Run(new CompanionForm());
    }
}

public sealed class CompanionForm : Form
{
    // Midnight Neon palette
    private static readonly Color Bg         = Color.FromArgb(9, 10, 16);
    private static readonly Color SidebarBg  = Color.FromArgb(13, 15, 24);
    private static readonly Color CardBg     = Color.FromArgb(18, 21, 34);
    private static readonly Color BorderCol  = Color.FromArgb(46, 40, 78);
    private static readonly Color Accent     = Color.FromArgb(157, 92, 255);
    private static readonly Color AccentCyan = Color.FromArgb(0, 229, 255);
    private static readonly Color GreenCol   = Color.FromArgb(46, 213, 115);
    private static readonly Color RedCol     = Color.FromArgb(255, 71, 87);
    private static readonly Color TextMain   = Color.FromArgb(238, 240, 255);
    private static readonly Color TextSub    = Color.FromArgb(143, 152, 184);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static readonly Regex RxJoining = new(
        @"! Joining game '([0-9a-f\-]{36})' place (\d+) at ([0-9\.]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RxUdmux = new(
        @"UDMUX Address = ([0-9\.]+), Port = (\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly DataStore _store = new();
    private readonly ClientState _state = new();
    private readonly HudOverlayForm _hud = new();
    private readonly CrosshairOverlayForm _crosshair = new();
    private readonly DimmerOverlayForm _dimmer = new();
    private readonly HotkeyManager _hotkeys = new();
    private readonly DiscordIpcClient _discord = new();
    private readonly NotifyIcon _tray = new();
    private readonly System.Windows.Forms.Timer _tickTimer = new();
    private readonly System.Windows.Forms.Timer _overlayTimer = new();
    private readonly CancellationTokenSource _cts = new();

    private string? _activeLogFile;
    private long _logPos;
    private DateTime _lastAutoRejoinUtc = DateTime.MinValue;
    private HttpListener? _bridge;

    // Navigation & Pages
    private readonly Dictionary<string, Panel> _pages = new();
    private readonly Dictionary<string, Button> _navButtons = new();
    private readonly Panel _contentHost = new();
    private readonly Label _lblStatusPill = new();

    // Live Tab Controls
    private readonly Label _lblGame = new();
    private readonly Label _lblRegion = new();
    private readonly Label _lblJob = new();
    private readonly Label _lblUptime = new();
    private readonly Label _lblMem = new();
    private readonly CheckBox _chkAutoRejoin = new();
    private readonly TextBox _txtSnipePlace = new();
    private readonly TextBox _txtSnipeJob = new();
    private readonly ListView _lvBreadcrumbs = new();
    private readonly RichTextBox _logBox = new();

    // Playtime Tab Controls
    private readonly ListView _lvPlaytime = new();

    // Overlays Tab Controls
    private readonly CheckBox _chkHud = new();
    private readonly CheckBox _chkCrosshair = new();
    private readonly ComboBox _cmbStyle = new();
    private readonly TextBox _txtCrossColor = new();
    private readonly TrackBar _trkCrossSize = new();
    private readonly TrackBar _trkCrossGap = new();
    private readonly CheckBox _chkDimmer = new();
    private readonly TrackBar _trkDimmerOp = new();
    private readonly CheckBox _chkDimmerWarm = new();

    // FPS & Mods Tab Controls
    private readonly CheckBox _chkNoGrass = new();
    private readonly CheckBox _chkLowTex = new();
    private readonly CheckBox _chkGraySky = new();
    private readonly CheckBox _chkLowLod = new();
    private readonly ComboBox _cmbRenderer = new();
    private readonly NumericUpDown _numFps = new();
    private readonly TrackBar _trkQuality = new();
    private readonly Label _lblQualityVal = new();

    // Tools & Bridge Tab Controls
    private readonly TrackBar _trkVolume = new();
    private readonly Label _lblVolVal = new();
    private readonly CheckBox _chkDiscord = new();
    private readonly TextBox _txtDiscordId = new();

    public CompanionForm()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("ScriptletRBX-Companion/2.0");

        Text = "Scriptlet RBX — External Client Companion";
        Size = new Size(920, 640);
        MinimumSize = new Size(840, 580);
        BackColor = Bg;
        ForeColor = TextMain;
        Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterScreen;

        BuildShell();
        BuildLivePage();
        BuildPlaytimePage();
        BuildOverlaysPage();
        BuildFpsModsPage();
        BuildToolsPage();
        SwitchPage("Live");

        ApplyOverlaySettings();
        RegisterHotkeys();
        BuildTray();

        if (_store.Settings.AutoDeployModsOnLaunch)
            AppendLog(RobloxEnvironment.DeployMods());

        _tickTimer.Interval = 1000;
        _tickTimer.Tick += (_, _) => RefreshProcessAndTimer();
        _tickTimer.Start();

        _overlayTimer.Interval = 220;
        _overlayTimer.Tick += (_, _) => SyncOverlays();
        _overlayTimer.Start();

        _ = Task.Run(() => LogWatcherLoopAsync(_cts.Token));
        _ = Task.Run(() => StartLocalBridgeAsync(_cts.Token));

        AppendLog("Scriptlet RBX Companion ready — 100% external, zero memory access.");
        AppendLog("Local bridge active at http://127.0.0.1:28475/status");
    }

    /* ══════════════════════════ UI SHELL ══════════════════════════ */

    private void BuildShell()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = SidebarBg };
        header.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderCol, 1);
            e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };

        var title = new Label
        {
            Text = "⚡ SCRIPTLET RBX  ·  CLIENT COMPANION",
            Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
            ForeColor = Accent,
            AutoSize = true,
            Location = new Point(18, 15)
        };

        _lblStatusPill.Text = "● IDLE";
        _lblStatusPill.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        _lblStatusPill.ForeColor = TextSub;
        _lblStatusPill.AutoSize = true;
        _lblStatusPill.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _lblStatusPill.Location = new Point(Width - 150, 18);

        header.Controls.Add(title);
        header.Controls.Add(_lblStatusPill);

        var sidebar = new Panel { Dock = DockStyle.Left, Width = 178, BackColor = SidebarBg, Padding = new Padding(10, 14, 10, 10) };
        sidebar.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderCol, 1);
            e.Graphics.DrawLine(pen, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
        };

        int y = 14;
        foreach (var (key, label) in new[]
        {
            ("Live", "⚡  Live Session"),
            ("Playtime", "⏱  Playtime"),
            ("Overlays", "🎯  Overlays & HUD"),
            ("FpsMods", "🚀  FPS & Mods"),
            ("Tools", "🔊  Audio & Bridge")
        })
        {
            var btn = new Button
            {
                Text = label,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(12, 0, 0, 0),
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                ForeColor = TextSub,
                BackColor = SidebarBg,
                Cursor = Cursors.Hand,
                Location = new Point(10, y),
                Size = new Size(156, 38)
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Click += (_, _) => SwitchPage(key);
            sidebar.Controls.Add(btn);
            _navButtons[key] = btn;
            y += 44;
        }

        var safeNote = new Label
        {
            Text = "Safe Mode\nZero memory reads\nZero DLL injection",
            ForeColor = Color.FromArgb(95, 105, 136),
            Font = new Font("Segoe UI", 8f),
            Dock = DockStyle.Bottom,
            Height = 56,
            TextAlign = ContentAlignment.BottomLeft
        };
        sidebar.Controls.Add(safeNote);

        _contentHost.Dock = DockStyle.Fill;
        _contentHost.BackColor = Bg;
        _contentHost.Padding = new Padding(14);

        Controls.Add(_contentHost);
        Controls.Add(sidebar);
        Controls.Add(header);
    }

    private Panel CreatePage(string key)
    {
        var p = new Panel { Dock = DockStyle.Fill, BackColor = Bg, Visible = false, AutoScroll = true };
        _pages[key] = p;
        _contentHost.Controls.Add(p);
        return p;
    }

    private void SwitchPage(string key)
    {
        foreach (var kv in _pages) kv.Value.Visible = kv.Key == key;
        foreach (var kv in _navButtons)
        {
            bool active = kv.Key == key;
            kv.Value.BackColor = active ? Color.FromArgb(32, 26, 56) : SidebarBg;
            kv.Value.ForeColor = active ? TextMain : TextSub;
        }
        if (key == "Playtime") RefreshPlaytimeList();
        if (key == "Live") RefreshBreadcrumbsList();
    }

    /* ══════════════════════════ PAGE 1: LIVE SESSION ══════════════════════════ */

    private void BuildLivePage()
    {
        var page = CreatePage("Live");

        // Card 1: Session Telemetry
        var cardLive = MakeCard("LIVE SESSION TELEMETRY", 0, 0, 695, 168);
        _lblGame.Text = "Not in a game";
        _lblGame.Font = new Font("Segoe UI", 12.5f, FontStyle.Bold);
        _lblGame.ForeColor = TextMain;
        _lblGame.SetBounds(14, 30, 440, 26);

        _lblRegion.Text = "Server Region: —";
        _lblRegion.ForeColor = AccentCyan;
        _lblRegion.SetBounds(14, 58, 440, 20);

        _lblJob.Text = "JobId: —";
        _lblJob.ForeColor = TextSub;
        _lblJob.SetBounds(14, 80, 440, 20);

        _lblUptime.Text = "Session: 00:00:00";
        _lblUptime.ForeColor = TextSub;
        _lblUptime.SetBounds(14, 102, 180, 20);

        _lblMem.Text = "Client RAM: —";
        _lblMem.ForeColor = TextSub;
        _lblMem.SetBounds(200, 102, 180, 20);

        _chkAutoRejoin.Text = "Auto-Rejoin on Disconnect";
        _chkAutoRejoin.ForeColor = TextMain;
        _chkAutoRejoin.Checked = _store.Settings.AutoRejoinOnDisconnect;
        _chkAutoRejoin.AutoSize = true;
        _chkAutoRejoin.Location = new Point(470, 34);
        _chkAutoRejoin.CheckedChanged += (_, _) =>
        {
            _store.Settings.AutoRejoinOnDisconnect = _chkAutoRejoin.Checked;
            _store.SaveSettings();
        };

        var btnRejoin = MakeButton("Rejoin", Accent, 14, 128, 86, (_, _) => RejoinCurrent());
        var btnHop = MakeButton("Server Hop", GreenCol, 106, 128, 98, async (_, _) => await HopEmptiestAsync());
        btnHop.ForeColor = Color.FromArgb(10, 22, 14);
        var btnCopy = MakeButton("Copy JobId", Color.FromArgb(34, 38, 58), 210, 128, 96, (_, _) => CopyJobId());
        var btnShot = MakeButton("Screenshot", Color.FromArgb(34, 38, 58), 312, 128, 96, (_, _) => TakeScreenshot());
        var btnKill = MakeButton("Kill Client", RedCol, 594, 128, 86, (_, _) => KillRoblox());

        cardLive.Controls.AddRange(new Control[]
        {
            _lblGame, _lblRegion, _lblJob, _lblUptime, _lblMem, _chkAutoRejoin,
            btnRejoin, btnHop, btnCopy, btnShot, btnKill
        });

        // Card 2: Direct Server Sniper
        var cardSnipe = MakeCard("DIRECT SERVER SNIPER (DEEP LINK)", 0, 178, 695, 76);
        _txtSnipePlace.PlaceholderText = "Place ID (e.g. 142823291)";
        StyleTextBox(_txtSnipePlace, 14, 34, 170);
        _txtSnipeJob.PlaceholderText = "Optional Server JobId (UUID)";
        StyleTextBox(_txtSnipeJob, 192, 34, 346);
        var btnLaunch = MakeButton("Launch Server", Accent, 546, 32, 134, (_, _) =>
        {
            var pid = _txtSnipePlace.Text.Trim();
            var jid = _txtSnipeJob.Text.Trim();
            if (!long.TryParse(pid, out _)) { AppendLog("Enter a valid numeric PlaceId."); return; }
            LaunchRoblox(pid, string.IsNullOrWhiteSpace(jid) ? null : jid);
        });
        cardSnipe.Controls.AddRange(new Control[] { _txtSnipePlace, _txtSnipeJob, btnLaunch });

        // Card 3: Server Breadcrumb History
        var cardHist = MakeCard("RECENT SERVER BREADCRUMBS (DOUBLE-CLICK TO REJOIN)", 0, 264, 695, 138);
        StyleListView(_lvBreadcrumbs, 12, 30, 671, 96);
        _lvBreadcrumbs.Columns.Add("Game", 200);
        _lvBreadcrumbs.Columns.Add("Region", 170);
        _lvBreadcrumbs.Columns.Add("JobId", 180);
        _lvBreadcrumbs.Columns.Add("Joined", 100);
        _lvBreadcrumbs.DoubleClick += (_, _) =>
        {
            if (_lvBreadcrumbs.SelectedItems.Count == 0) return;
            if (_lvBreadcrumbs.SelectedItems[0].Tag is ServerBreadcrumb b)
                LaunchRoblox(b.PlaceId, b.JobId);
        };
        cardHist.Controls.Add(_lvBreadcrumbs);

        // Card 4: Event Feed
        var cardLog = MakeCard("LIVE CLIENT EVENT FEED", 0, 412, 695, 132);
        _logBox.BackColor = Bg;
        _logBox.ForeColor = Color.FromArgb(196, 206, 232);
        _logBox.BorderStyle = BorderStyle.None;
        _logBox.ReadOnly = true;
        _logBox.Font = new Font("Consolas", 8.5f);
        _logBox.SetBounds(12, 30, 671, 92);
        cardLog.Controls.Add(_logBox);

        page.Controls.AddRange(new Control[] { cardLive, cardSnipe, cardHist, cardLog });
    }

    /* ══════════════════════════ PAGE 2: PLAYTIME TRACKER ══════════════════════════ */

    private void BuildPlaytimePage()
    {
        var page = CreatePage("Playtime");

        var cardPt = MakeCard("STEAM-STYLE LOCAL PLAYTIME TRACKER", 0, 0, 695, 535);
        StyleListView(_lvPlaytime, 14, 34, 667, 442);
        _lvPlaytime.Columns.Add("Experience", 250);
        _lvPlaytime.Columns.Add("Place ID", 105);
        _lvPlaytime.Columns.Add("Total Playtime", 125);
        _lvPlaytime.Columns.Add("Sessions", 75);
        _lvPlaytime.Columns.Add("Last Played", 100);

        var btnPlaySelected = MakeButton("Launch Selected Game", Accent, 14, 488, 170, (_, _) =>
        {
            if (_lvPlaytime.SelectedItems.Count == 0) return;
            if (_lvPlaytime.SelectedItems[0].Tag is PlaytimeEntry pe) LaunchRoblox(pe.PlaceId, null);
        });
        var btnRefresh = MakeButton("Refresh", Color.FromArgb(34, 38, 58), 192, 488, 90, (_, _) => RefreshPlaytimeList());
        var btnClearPt = MakeButton("Reset Tracker", RedCol, 565, 488, 116, (_, _) =>
        {
            _store.Playtime.Clear();
            _store.SavePlaytime();
            RefreshPlaytimeList();
            AppendLog("Playtime tracker reset.");
        });

        cardPt.Controls.AddRange(new Control[] { _lvPlaytime, btnPlaySelected, btnRefresh, btnClearPt });
        page.Controls.Add(cardPt);
    }

    /* ══════════════════════════ PAGE 3: OVERLAYS & HUD ══════════════════════════ */

    private void BuildOverlaysPage()
    {
        var page = CreatePage("Overlays");
        var s = _store.Settings;

        // Mini HUD Card
        var cardHud = MakeCard("IN-GAME CLICK-THROUGH MINI HUD (CTRL+SHIFT+H)", 0, 0, 695, 86);
        _chkHud.Text = "Show floating Region / Timer / RAM bar over the Roblox window (auto-hides on Alt-Tab)";
        _chkHud.ForeColor = TextMain;
        _chkHud.Checked = s.HudEnabled;
        _chkHud.AutoSize = true;
        _chkHud.Location = new Point(16, 38);
        _chkHud.CheckedChanged += (_, _) => { s.HudEnabled = _chkHud.Checked; _store.SaveSettings(); };
        cardHud.Controls.Add(_chkHud);

        // Crosshair Card
        var cardCh = MakeCard("CUSTOM CENTER CROSSHAIR OVERLAY (CTRL+SHIFT+X)", 0, 96, 695, 195);
        _chkCrosshair.Text = "Enable click-through center crosshair on Roblox window";
        _chkCrosshair.ForeColor = TextMain;
        _chkCrosshair.Checked = s.CrosshairEnabled;
        _chkCrosshair.AutoSize = true;
        _chkCrosshair.Location = new Point(16, 34);
        _chkCrosshair.CheckedChanged += (_, _) => { s.CrosshairEnabled = _chkCrosshair.Checked; _store.SaveSettings(); };

        var lblStyle = new Label { Text = "Style:", ForeColor = TextSub, Location = new Point(16, 72), AutoSize = true };
        _cmbStyle.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbStyle.BackColor = Bg;
        _cmbStyle.ForeColor = TextMain;
        _cmbStyle.Items.AddRange(new object[] { "CrossDot", "Cross", "Dot", "Ring" });
        _cmbStyle.SelectedItem = s.CrosshairStyle;
        _cmbStyle.SetBounds(75, 68, 120, 24);
        _cmbStyle.SelectedIndexChanged += (_, _) => SaveAndApplyOverlay();

        var lblCol = new Label { Text = "Hex Color:", ForeColor = TextSub, Location = new Point(220, 72), AutoSize = true };
        _txtCrossColor.Text = s.CrosshairColorHex;
        StyleTextBox(_txtCrossColor, 292, 68, 90);
        _txtCrossColor.TextChanged += (_, _) => SaveAndApplyOverlay();

        var btnPickCol = MakeButton("Pick Color", Accent, 390, 66, 94, (_, _) =>
        {
            using var cd = new ColorDialog();
            if (cd.ShowDialog() == DialogResult.OK)
                _txtCrossColor.Text = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
        });

        var lblSize = new Label { Text = "Arm Size:", ForeColor = TextSub, Location = new Point(16, 114), AutoSize = true };
        _trkCrossSize.Minimum = 3; _trkCrossSize.Maximum = 20; _trkCrossSize.Value = Math.Clamp(s.CrosshairSize, 3, 20);
        _trkCrossSize.TickStyle = TickStyle.None;
        _trkCrossSize.SetBounds(95, 110, 180, 26);
        _trkCrossSize.ValueChanged += (_, _) => SaveAndApplyOverlay();

        var lblGap = new Label { Text = "Center Gap:", ForeColor = TextSub, Location = new Point(300, 114), AutoSize = true };
        _trkCrossGap.Minimum = 0; _trkCrossGap.Maximum = 10; _trkCrossGap.Value = Math.Clamp(s.CrosshairGap, 0, 10);
        _trkCrossGap.TickStyle = TickStyle.None;
        _trkCrossGap.SetBounds(385, 110, 180, 26);
        _trkCrossGap.ValueChanged += (_, _) => SaveAndApplyOverlay();

        var lblTip = new Label
        {
            Text = "Rendered via Win32 WS_EX_TRANSPARENT layered window — never hooks DirectX or Roblox.",
            ForeColor = TextSub, Font = new Font("Segoe UI", 8.2f), Location = new Point(16, 156), AutoSize = true
        };

        cardCh.Controls.AddRange(new Control[]
        {
            _chkCrosshair, lblStyle, _cmbStyle, lblCol, _txtCrossColor, btnPickCol,
            lblSize, _trkCrossSize, lblGap, _trkCrossGap, lblTip
        });

        // Night Dimmer & Screenshots Card
        var cardDim = MakeCard("NIGHT DIMMER TINT & GAME-SORTED SCREENSHOTS", 0, 301, 695, 180);
        _chkDimmer.Text = "Enable click-through Night Dimmer tint locked to Roblox window";
        _chkDimmer.ForeColor = TextMain;
        _chkDimmer.Checked = s.DimmerEnabled;
        _chkDimmer.AutoSize = true;
        _chkDimmer.Location = new Point(16, 36);
        _chkDimmer.CheckedChanged += (_, _) => SaveAndApplyOverlay();

        var lblDimOp = new Label { Text = "Dimmer Strength:", ForeColor = TextSub, Location = new Point(16, 72), AutoSize = true };
        _trkDimmerOp.Minimum = 5; _trkDimmerOp.Maximum = 70; _trkDimmerOp.Value = Math.Clamp(s.DimmerOpacity, 5, 70);
        _trkDimmerOp.TickStyle = TickStyle.None;
        _trkDimmerOp.SetBounds(130, 68, 220, 26);
        _trkDimmerOp.ValueChanged += (_, _) => SaveAndApplyOverlay();

        _chkDimmerWarm.Text = "Warm Amber Night Filter";
        _chkDimmerWarm.ForeColor = TextMain;
        _chkDimmerWarm.Checked = s.DimmerWarmTint;
        _chkDimmerWarm.AutoSize = true;
        _chkDimmerWarm.Location = new Point(370, 72);
        _chkDimmerWarm.CheckedChanged += (_, _) => SaveAndApplyOverlay();

        var btnOpenCaps = MakeButton("Open Captures Folder", Color.FromArgb(34, 38, 58), 16, 124, 165, (_, _) =>
        {
            Directory.CreateDirectory(RobloxEnvironment.CapturesRoot);
            Process.Start(new ProcessStartInfo(RobloxEnvironment.CapturesRoot) { UseShellExecute = true });
        });
        var btnSnapNow = MakeButton("Capture Roblox Now (Ctrl+Shift+S)", Accent, 190, 124, 230, (_, _) => TakeScreenshot());

        cardDim.Controls.AddRange(new Control[]
        {
            _chkDimmer, lblDimOp, _trkDimmerOp, _chkDimmerWarm, btnOpenCaps, btnSnapNow
        });

        page.Controls.AddRange(new Control[] { cardHud, cardCh, cardDim });
    }

    /* ══════════════════════════ PAGE 4: FPS, FASTFLAGS & MODS ══════════════════════════ */

    private void BuildFpsModsPage()
    {
        var page = CreatePage("FpsMods");

        // Allowlisted FastFlags
        var cardFf = MakeCard("SAFE ALLOWLISTED FASTFLAGS (CLIENTAPPSETTINGS.JSON)", 0, 0, 695, 200);
        _chkNoGrass.Text = "Disable Terrain Grass (FIntFRMMaxGrassDistance = 0)";
        _chkNoGrass.ForeColor = TextMain; _chkNoGrass.AutoSize = true; _chkNoGrass.Location = new Point(16, 34);

        _chkLowTex.Text = "Low-VRAM Texture Override (DFIntTextureQualityOverride = 1)";
        _chkLowTex.ForeColor = TextMain; _chkLowTex.AutoSize = true; _chkLowTex.Location = new Point(16, 60);

        _chkGraySky.Text = "Flat Gray Skybox (FFlagDebugSkyGray = true)";
        _chkGraySky.ForeColor = TextMain; _chkGraySky.AutoSize = true; _chkGraySky.Location = new Point(16, 86);

        _chkLowLod.Text = "Aggressive Distant Geometry LOD (DFIntCSGLevelOfDetailSwitchingDistance = 100)";
        _chkLowLod.ForeColor = TextMain; _chkLowLod.AutoSize = true; _chkLowLod.Location = new Point(16, 112);

        var lblRen = new Label { Text = "Graphics API:", ForeColor = TextSub, Location = new Point(440, 36), AutoSize = true };
        _cmbRenderer.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbRenderer.BackColor = Bg; _cmbRenderer.ForeColor = TextMain;
        _cmbRenderer.Items.AddRange(new object[] { "Default", "DirectX 11", "Vulkan", "OpenGL" });
        _cmbRenderer.SelectedIndex = 0;
        _cmbRenderer.SetBounds(530, 32, 140, 24);

        var btnMaxFps = MakeButton("Low-Spec Max FPS Preset", GreenCol, 16, 152, 180, (_, _) =>
        {
            _chkNoGrass.Checked = _chkLowTex.Checked = _chkGraySky.Checked = _chkLowLod.Checked = true;
            _cmbRenderer.SelectedItem = "DirectX 11";
            AppendLog(RobloxEnvironment.ApplyAllowlistedFastFlags(true, true, true, true, "DirectX 11"));
        });
        btnMaxFps.ForeColor = Color.FromArgb(10, 22, 14);

        var btnApplyFf = MakeButton("Save Selected Flags", Accent, 204, 152, 150, (_, _) =>
            AppendLog(RobloxEnvironment.ApplyAllowlistedFastFlags(
                _chkNoGrass.Checked, _chkLowTex.Checked, _chkGraySky.Checked, _chkLowLod.Checked,
                _cmbRenderer.SelectedItem?.ToString() ?? "Default")));

        var btnResetFf = MakeButton("Reset Flags", RedCol, 362, 152, 110, (_, _) =>
            AppendLog(RobloxEnvironment.ClearFastFlags()));

        cardFf.Controls.AddRange(new Control[]
        {
            _chkNoGrass, _chkLowTex, _chkGraySky, _chkLowLod, lblRen, _cmbRenderer,
            btnMaxFps, btnApplyFf, btnResetFf
        });

        // Client XML Settings & Maintenance
        var cardXml = MakeCard("CLIENT XML SETTINGS & CACHE MAINTENANCE", 0, 210, 695, 130);
        var (fps, qual) = RobloxEnvironment.ReadXmlSettings();

        var lblFps = new Label { Text = "FramerateCap:", ForeColor = TextSub, Location = new Point(16, 40), AutoSize = true };
        _numFps.Minimum = 30; _numFps.Maximum = 9999; _numFps.Value = fps;
        _numFps.BackColor = Bg; _numFps.ForeColor = TextMain;
        _numFps.SetBounds(115, 37, 90, 24);

        var lblQual = new Label { Text = "Graphics Level:", ForeColor = TextSub, Location = new Point(240, 40), AutoSize = true };
        _trkQuality.Minimum = 1; _trkQuality.Maximum = 10; _trkQuality.Value = qual;
        _trkQuality.TickStyle = TickStyle.None;
        _trkQuality.SetBounds(340, 36, 160, 26);
        _trkQuality.ValueChanged += (_, _) => _lblQualityVal.Text = _trkQuality.Value.ToString();

        _lblQualityVal.Text = qual.ToString();
        _lblQualityVal.ForeColor = AccentCyan;
        _lblQualityVal.SetBounds(508, 40, 30, 20);

        var btnSaveXml = MakeButton("Save XML Config", Accent, 16, 82, 140, (_, _) =>
            AppendLog(RobloxEnvironment.SaveXmlSettings((int)_numFps.Value, _trkQuality.Value)));
        var btnClean = MakeButton("Clean Temp Cache & Old Logs", Color.FromArgb(34, 38, 58), 164, 82, 210, (_, _) =>
            AppendLog(RobloxEnvironment.CleanTempAndOldLogs()));

        cardXml.Controls.AddRange(new Control[] { lblFps, _numFps, lblQual, _trkQuality, _lblQualityVal, btnSaveXml, btnClean });

        // Cosmetic Mod Deployer
        var cardMod = MakeCard("UPDATE-PROOF COSMETIC MOD MANAGER (SOUNDS, CURSORS, SKYBOXES)", 0, 350, 695, 145);
        var lblModDesc = new Label
        {
            Text = "Drop assets into the Mods folder matching Roblox paths (e.g. content\\sounds\\ouch.ogg or\ncontent\\textures\\Cursors\\KeyboardMouse\\ArrowCursor.png). Executables & DLLs are blocked.",
            ForeColor = TextSub, Location = new Point(16, 32), Size = new Size(650, 38)
        };

        var chkAutoMod = new CheckBox
        {
            Text = "Auto-sync mods when Companion starts",
            ForeColor = TextMain, Checked = _store.Settings.AutoDeployModsOnLaunch,
            AutoSize = true, Location = new Point(16, 74)
        };
        chkAutoMod.CheckedChanged += (_, _) => { _store.Settings.AutoDeployModsOnLaunch = chkAutoMod.Checked; _store.SaveSettings(); };

        var btnOpenMods = MakeButton("Open Mods Folder", Color.FromArgb(34, 38, 58), 16, 102, 144, (_, _) =>
        {
            Directory.CreateDirectory(RobloxEnvironment.ModsRoot);
            Process.Start(new ProcessStartInfo(RobloxEnvironment.ModsRoot) { UseShellExecute = true });
        });
        var btnDeploy = MakeButton("Deploy Mods Now", Accent, 168, 102, 144, (_, _) => AppendLog(RobloxEnvironment.DeployMods()));
        var btnRestore = MakeButton("Restore Backups", RedCol, 320, 102, 144, (_, _) => AppendLog(RobloxEnvironment.RestoreMods()));

        cardMod.Controls.AddRange(new Control[] { lblModDesc, chkAutoMod, btnOpenMods, btnDeploy, btnRestore });
        page.Controls.AddRange(new Control[] { cardFf, cardXml, cardMod });
    }

    /* ══════════════════════════ PAGE 5: AUDIO, DISCORD & BRIDGE ══════════════════════════ */

    private void BuildToolsPage()
    {
        var page = CreatePage("Tools");

        // Per-App Roblox Audio Controller
        var cardAud = MakeCard("PER-APP ROBLOX AUDIO MIXER (CTRL+SHIFT+M TO MUTE)", 0, 0, 695, 118);
        var lblVol = new Label { Text = "Roblox Volume:", ForeColor = TextSub, Location = new Point(16, 40), AutoSize = true };
        _trkVolume.Minimum = 0; _trkVolume.Maximum = 100; _trkVolume.Value = 100;
        _trkVolume.TickStyle = TickStyle.None;
        _trkVolume.SetBounds(125, 36, 260, 26);
        _trkVolume.ValueChanged += (_, _) =>
        {
            _lblVolVal.Text = _trkVolume.Value + "%";
            RobloxAudioController.SetVolumePercent(_trkVolume.Value);
        };
        _lblVolVal.Text = "100%"; _lblVolVal.ForeColor = AccentCyan; _lblVolVal.SetBounds(395, 40, 48, 20);

        var btnMute = MakeButton("Mute / Unmute Roblox Only", Accent, 455, 34, 210, (_, _) => ToggleRobloxMute());
        var lblAudNote = new Label
        {
            Text = "Controls only RobloxPlayerBeta.exe via Windows Core Audio — your music & browser stay untouched.",
            ForeColor = TextSub, Font = new Font("Segoe UI", 8.2f), Location = new Point(16, 82), AutoSize = true
        };
        cardAud.Controls.AddRange(new Control[] { lblVol, _trkVolume, _lblVolVal, btnMute, lblAudNote });

        // Discord Rich Presence
        var cardRpc = MakeCard("ZERO-DEPENDENCY DISCORD RICH PRESENCE (NAMED PIPE IPC)", 0, 128, 695, 126);
        _chkDiscord.Text = "Broadcast active Roblox game & server region to Discord";
        _chkDiscord.ForeColor = TextMain;
        _chkDiscord.Checked = _store.Settings.DiscordRpcEnabled;
        _chkDiscord.AutoSize = true;
        _chkDiscord.Location = new Point(16, 36);
        _chkDiscord.CheckedChanged += (_, _) =>
        {
            _store.Settings.DiscordRpcEnabled = _chkDiscord.Checked;
            _store.SaveSettings();
            if (!_chkDiscord.Checked) _discord.ClearPresence();
            else SyncDiscordRpc();
        };

        var lblCid = new Label { Text = "Discord App Client ID:", ForeColor = TextSub, Location = new Point(16, 74), AutoSize = true };
        _txtDiscordId.Text = _store.Settings.DiscordClientId;
        _txtDiscordId.PlaceholderText = "Paste Application ID from discord.com/developers/applications";
        StyleTextBox(_txtDiscordId, 165, 70, 360);
        var btnSaveRpc = MakeButton("Save & Sync", Accent, 535, 68, 130, (_, _) =>
        {
            _store.Settings.DiscordClientId = _txtDiscordId.Text.Trim();
            _store.SaveSettings();
            SyncDiscordRpc();
            AppendLog("Discord RPC settings updated.");
        });
        cardRpc.Controls.AddRange(new Control[] { _chkDiscord, lblCid, _txtDiscordId, btnSaveRpc });

        // Hotkeys & Localhost Bridge Reference
        var cardKeys = MakeCard("GLOBAL HOTKEYS & CHROME USERSCRIPT BRIDGE", 0, 264, 695, 225);
        var info = new Label
        {
            ForeColor = TextMain,
            Font = new Font("Consolas", 9f),
            Location = new Point(16, 34),
            Size = new Size(660, 178),
            Text =
                "GLOBAL IN-GAME HOTKEYS (work while focused in Roblox)\n" +
                "  Ctrl + Shift + H   Toggle Mini HUD Overlay\n" +
                "  Ctrl + Shift + X   Toggle Center Crosshair\n" +
                "  Ctrl + Shift + S   Capture Game-Sorted Screenshot\n" +
                "  Ctrl + Shift + M   Mute / Unmute Roblox Audio\n" +
                "  Ctrl + Shift + R   Rejoin Current Server\n" +
                "  Ctrl + Shift + J   Server Hop (Emptiest Open Server)\n\n" +
                "LOCALHOST BRIDGE FOR SCRIPTLET RBX (CHROME USERSCRIPT)\n" +
                "  GET http://127.0.0.1:28475/status     Live state, region & RAM\n" +
                "  GET http://127.0.0.1:28475/playtime   Local playtime JSON\n" +
                "  GET http://127.0.0.1:28475/rejoin     Trigger rejoin\n" +
                "  GET http://127.0.0.1:28475/hop        Trigger emptiest server hop"
        };
        cardKeys.Controls.Add(info);

        page.Controls.AddRange(new Control[] { cardAud, cardRpc, cardKeys });
    }

    /* ══════════════════════════ HELPERS ══════════════════════════ */

    private Panel MakeCard(string heading, int x, int y, int w, int h)
    {
        var p = new Panel { BackColor = CardBg, Location = new Point(x, y), Size = new Size(w, h) };
        p.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderCol, 1);
            e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
        };
        p.Controls.Add(new Label
        {
            Text = heading,
            Font = new Font("Segoe UI", 8f, FontStyle.Bold),
            ForeColor = TextSub,
            Location = new Point(14, 10),
            AutoSize = true
        });
        return p;
    }

    private Button MakeButton(string text, Color bg, int x, int y, int w, EventHandler click)
    {
        var b = new Button
        {
            Text = text, BackColor = bg, ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
            Cursor = Cursors.Hand, Location = new Point(x, y), Size = new Size(w, 29)
        };
        b.FlatAppearance.BorderSize = 0;
        b.Click += click;
        return b;
    }

    private static void StyleTextBox(TextBox tb, int x, int y, int w)
    {
        tb.BackColor = Bg;
        tb.ForeColor = TextMain;
        tb.BorderStyle = BorderStyle.FixedSingle;
        tb.SetBounds(x, y, w, 25);
    }

    private static void StyleListView(ListView lv, int x, int y, int w, int h)
    {
        lv.View = View.Details;
        lv.FullRowSelect = true;
        lv.BackColor = Bg;
        lv.ForeColor = TextMain;
        lv.BorderStyle = BorderStyle.FixedSingle;
        lv.SetBounds(x, y, w, h);
    }

    private void SaveAndApplyOverlay()
    {
        var s = _store.Settings;
        s.CrosshairStyle = _cmbStyle.SelectedItem?.ToString() ?? "CrossDot";
        s.CrosshairColorHex = _txtCrossColor.Text.Trim();
        s.CrosshairSize = _trkCrossSize.Value;
        s.CrosshairGap = _trkCrossGap.Value;
        s.DimmerEnabled = _chkDimmer.Checked;
        s.DimmerOpacity = _trkDimmerOp.Value;
        s.DimmerWarmTint = _chkDimmerWarm.Checked;
        _store.SaveSettings();
        ApplyOverlaySettings();
    }

    private void ApplyOverlaySettings()
    {
        var s = _store.Settings;
        _crosshair.Configure(s.CrosshairStyle, s.CrosshairColorHex, s.CrosshairSize, s.CrosshairThickness, s.CrosshairGap);
        _dimmer.Configure(s.DimmerOpacity, s.DimmerWarmTint);
    }

    private void SyncOverlays()
    {
        if (RobloxWindowHelper.TryGetForegroundRobloxRect(out var rect))
        {
            _dimmer.SyncToRect(rect, _store.Settings.DimmerEnabled);
            _hud.SyncToRect(rect, _store.Settings.HudEnabled);
            _crosshair.SyncToRect(rect, _store.Settings.CrosshairEnabled);
        }
        else
        {
            if (_hud.Visible) _hud.Hide();
            if (_crosshair.Visible) _crosshair.Hide();
            if (_dimmer.Visible) _dimmer.Hide();
        }
    }

    private void RegisterHotkeys()
    {
        uint mod = HotkeyManager.MOD_CTRL | HotkeyManager.MOD_SHIFT;
        _hotkeys.Register(mod, Keys.H, () =>
        {
            _store.Settings.HudEnabled = !_store.Settings.HudEnabled;
            _chkHud.Checked = _store.Settings.HudEnabled;
            _store.SaveSettings();
        });
        _hotkeys.Register(mod, Keys.X, () =>
        {
            _store.Settings.CrosshairEnabled = !_store.Settings.CrosshairEnabled;
            _chkCrosshair.Checked = _store.Settings.CrosshairEnabled;
            _store.SaveSettings();
        });
        _hotkeys.Register(mod, Keys.S, TakeScreenshot);
        _hotkeys.Register(mod, Keys.M, ToggleRobloxMute);
        _hotkeys.Register(mod, Keys.R, RejoinCurrent);
        _hotkeys.Register(mod, Keys.J, () => _ = HopEmptiestAsync());
    }

    private void BuildTray()
    {
        _tray.Icon = SystemIcons.Application;
        _tray.Text = "Scriptlet RBX Companion";
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open Companion", null, (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); });
        menu.Items.Add("Rejoin Server", null, (_, _) => RejoinCurrent());
        menu.Items.Add("Server Hop (Emptiest)", null, async (_, _) => await HopEmptiestAsync());
        menu.Items.Add("Toggle Crosshair", null, (_, _) => { _chkCrosshair.Checked = !_chkCrosshair.Checked; });
        menu.Items.Add("Exit", null, (_, _) => { _tray.Visible = false; Application.Exit(); });
        _tray.ContextMenuStrip = menu;
    }

    /* ══════════════════════════ LOG WATCHER & TELEMETRY ══════════════════════════ */

    private async Task LogWatcherLoopAsync(CancellationToken ct)
    {
        var logsDir = Path.Combine(RobloxEnvironment.RobloxRoot, "logs");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Directory.Exists(logsDir))
                {
                    var latest = Directory.GetFiles(logsDir, "*_Player_*_last.log")
                        .Select(f => new FileInfo(f))
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .FirstOrDefault();

                    if (latest != null && latest.FullName != _activeLogFile)
                    {
                        _activeLogFile = latest.FullName;
                        _logPos = 0;
                        AppendLog($"Attached to log: {latest.Name}");
                    }

                    if (_activeLogFile != null && File.Exists(_activeLogFile))
                    {
                        using var fs = new FileStream(_activeLogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        if (fs.Length < _logPos) _logPos = 0;
                        fs.Seek(_logPos, SeekOrigin.Begin);
                        using var sr = new StreamReader(fs, Encoding.UTF8);
                        string? line;
                        while ((line = await sr.ReadLineAsync(ct)) != null)
                            ParseLogLine(line);
                        _logPos = fs.Position;
                    }
                }
            }
            catch { }

            await Task.Delay(700, ct);
        }
    }

    private void ParseLogLine(string line)
    {
        var mJoin = RxJoining.Match(line);
        if (mJoin.Success)
        {
            FlushCurrentPlaytime();
            _state.JobId = mJoin.Groups[1].Value;
            _state.PlaceId = mJoin.Groups[2].Value;
            _state.ServerIp = mJoin.Groups[3].Value;
            _state.InGame = true;
            _state.JoinedAtUtc = DateTime.UtcNow;
            _state.GameName = $"Place #{_state.PlaceId}";
            _state.ServerRegion = "Resolving…";

            _store.AddBreadcrumb(_state.PlaceId, _state.GameName, _state.JobId, _state.ServerRegion);
            AppendLog($"Joining Place {_state.PlaceId} · Job {_state.JobId[..8]}…");
            UpdateUiState();
            BeginInvoke(RefreshBreadcrumbsList);

            _ = ResolveGameNameAsync(_state.PlaceId, _state.JobId);
            _ = ResolveRegionAsync(_state.ServerIp, _state.JobId);
            SyncDiscordRpc();
            return;
        }

        var mUdmux = RxUdmux.Match(line);
        if (mUdmux.Success)
        {
            var ip = mUdmux.Groups[1].Value;
            if (ip != _state.ServerIp)
            {
                _state.ServerIp = ip;
                _ = ResolveRegionAsync(ip, _state.JobId);
            }
            return;
        }

        if (line.Contains("Time to disconnect replication data:", StringComparison.Ordinal) ||
            line.Contains("leaveUGCGameInternal", StringComparison.Ordinal))
        {
            if (_state.InGame)
            {
                FlushCurrentPlaytime();
                _state.InGame = false;
                _state.JoinedAtUtc = null;
                AppendLog("Disconnected from server.");
                UpdateUiState();
                _discord.ClearPresence();

                if (_store.Settings.AutoRejoinOnDisconnect &&
                    !string.IsNullOrWhiteSpace(_state.PlaceId) &&
                    (DateTime.UtcNow - _lastAutoRejoinUtc).TotalSeconds > 20)
                {
                    _lastAutoRejoinUtc = DateTime.UtcNow;
                    AppendLog("Auto-Rejoin triggered — reconnecting in 3s…");
                    _ = Task.Delay(3000).ContinueWith(_ => LaunchRoblox(_state.PlaceId, null));
                }
            }
        }
    }

    private void FlushCurrentPlaytime()
    {
        if (_state.InGame && _state.JoinedAtUtc.HasValue && !string.IsNullOrWhiteSpace(_state.PlaceId))
        {
            var secs = (DateTime.UtcNow - _state.JoinedAtUtc.Value).TotalSeconds;
            _store.RecordSession(_state.PlaceId, _state.GameName, secs);
        }
    }

    private async Task ResolveGameNameAsync(string placeId, string jobId)
    {
        try
        {
            var uniJson = await Http.GetStringAsync($"https://apis.roblox.com/universes/v1/places/{placeId}/universe");
            using var uDoc = JsonDocument.Parse(uniJson);
            if (!uDoc.RootElement.TryGetProperty("universeId", out var uidEl)) return;
            var uid = uidEl.GetInt64();

            var gJson = await Http.GetStringAsync($"https://games.roblox.com/v1/games?universeIds={uid}");
            using var gDoc = JsonDocument.Parse(gJson);
            var name = gDoc.RootElement.GetProperty("data")[0].GetProperty("name").GetString();
            if (!string.IsNullOrWhiteSpace(name))
            {
                _state.GameName = name;
                _store.UpdateBreadcrumbMeta(jobId, gameName: name);
                AppendLog($"Resolved game: {name}");
                UpdateUiState();
                BeginInvoke(RefreshBreadcrumbsList);
                SyncDiscordRpc();
            }
        }
        catch { }
    }

    private async Task ResolveRegionAsync(string ip, string jobId)
    {
        if (string.IsNullOrWhiteSpace(ip) || ip.StartsWith("127.")) return;
        try
        {
            var json = await Http.GetStringAsync($"http://ip-api.com/json/{ip}?fields=status,country,regionName,city");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.GetProperty("status").GetString() == "success")
            {
                var city = doc.RootElement.GetProperty("city").GetString();
                var reg = doc.RootElement.GetProperty("regionName").GetString();
                var country = doc.RootElement.GetProperty("country").GetString();
                _state.ServerRegion = $"{city}, {reg} ({country})";
                _store.UpdateBreadcrumbMeta(jobId, region: _state.ServerRegion);
                AppendLog($"Server location: {_state.ServerRegion}");
                UpdateUiState();
                BeginInvoke(RefreshBreadcrumbsList);
                SyncDiscordRpc();
            }
        }
        catch { }
    }

    private void SyncDiscordRpc()
    {
        if (!_store.Settings.DiscordRpcEnabled || string.IsNullOrWhiteSpace(_store.Settings.DiscordClientId)) return;
        if (!_state.InGame) { _discord.ClearPresence(); return; }
        _discord.UpdatePresence(_store.Settings.DiscordClientId, $"Playing {_state.GameName}", $"Region: {_state.ServerRegion}", _state.JoinedAtUtc);
    }

    /* ══════════════════════════ ACTIONS & BRIDGE ══════════════════════════ */

    private void LaunchRoblox(string placeId, string? jobId)
    {
        var uri = string.IsNullOrWhiteSpace(jobId)
            ? $"roblox://experiences/start?placeId={placeId}"
            : $"roblox://experiences/start?placeId={placeId}&gameInstanceId={Uri.EscapeDataString(jobId)}";
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        AppendLog($"Launched: {uri}");
    }

    private void RejoinCurrent()
    {
        if (string.IsNullOrWhiteSpace(_state.PlaceId)) { AppendLog("No active PlaceId detected yet."); return; }
        LaunchRoblox(_state.PlaceId, string.IsNullOrWhiteSpace(_state.JobId) ? null : _state.JobId);
    }

    private async Task HopEmptiestAsync()
    {
        if (string.IsNullOrWhiteSpace(_state.PlaceId)) { AppendLog("Join a game first to server hop."); return; }
        AppendLog($"Finding emptiest open server for Place {_state.PlaceId}…");
        try
        {
            var url = $"https://games.roblox.com/v1/games/{_state.PlaceId}/servers/Public?sortOrder=Asc&limit=100&excludeFullGames=true";
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            foreach (var s in doc.RootElement.GetProperty("data").EnumerateArray())
            {
                var id = s.GetProperty("id").GetString();
                var playing = s.GetProperty("playing").GetInt32();
                var max = s.GetProperty("maxPlayers").GetInt32();
                if (!string.IsNullOrWhiteSpace(id) && id != _state.JobId && playing > 0 && playing < max)
                {
                    AppendLog($"Hopping to {id[..8]}… ({playing}/{max} players)");
                    LaunchRoblox(_state.PlaceId, id);
                    return;
                }
            }
            AppendLog("No alternative open servers returned.");
        }
        catch (Exception ex) { AppendLog("Server hop failed: " + ex.Message); }
    }

    private void CopyJobId()
    {
        if (string.IsNullOrWhiteSpace(_state.JobId)) return;
        Clipboard.SetText(_state.JobId);
        AppendLog("Copied JobId to clipboard.");
    }

    private void TakeScreenshot()
    {
        var saved = RobloxWindowHelper.CaptureRobloxScreenshot(_state.InGame ? _state.GameName : "Roblox");
        AppendLog(saved != null ? $"Screenshot saved: {saved}" : "Roblox window not found for screenshot.");
    }

    private void ToggleRobloxMute()
    {
        if (RobloxAudioController.ToggleMute(out bool muted))
            AppendLog(muted ? "Roblox audio MUTED." : "Roblox audio UNMUTED.");
        else
            AppendLog("No active Roblox audio session found.");
    }

    private void KillRoblox()
    {
        FlushCurrentPlaytime();
        var procs = Process.GetProcessesByName("RobloxPlayerBeta");
        foreach (var p in procs) { try { p.Kill(true); } catch { } }
        AppendLog(procs.Length > 0 ? $"Terminated {procs.Length} Roblox process(es)." : "Roblox is not running.");
    }

    private async Task StartLocalBridgeAsync(CancellationToken ct)
    {
        try
        {
            _bridge = new HttpListener();
            _bridge.Prefixes.Add("http://127.0.0.1:28475/");
            _bridge.Start();

            while (!ct.IsCancellationRequested && _bridge.IsListening)
            {
                var ctx = await _bridge.GetContextAsync();
                ctx.Response.Headers.Add("Access-Control-Allow-Origin", "*");
                ctx.Response.ContentType = "application/json";

                var path = ctx.Request.Url?.AbsolutePath ?? "/";
                object payload = path switch
                {
                    "/playtime" => new { ok = true, playtime = _store.Playtime.Values.OrderByDescending(x => x.TotalSeconds) },
                    "/history"  => new { ok = true, servers = _store.Breadcrumbs },
                    "/rejoin"   => InvokeAction(() => { BeginInvoke(RejoinCurrent); return new { ok = true, action = "rejoin" }; }),
                    "/hop"      => InvokeAction(() => { _ = HopEmptiestAsync(); return new { ok = true, action = "hop" }; }),
                    _           => new { ok = true, state = _state }
                };

                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
                await ctx.Response.OutputStream.WriteAsync(bytes, ct);
                ctx.Response.Close();
            }
        }
        catch { }
    }

    private static object InvokeAction(Func<object> fn) => fn();

    /* ══════════════════════════ UI REFRESHERS ══════════════════════════ */

    private void RefreshProcessAndTimer()
    {
        var procs = Process.GetProcessesByName("RobloxPlayerBeta");
        _state.ProcessRunning = procs.Length > 0;
        _state.MemoryMb = procs.Sum(p => { try { return p.WorkingSet64 / (1024 * 1024); } catch { return 0; } });

        if (!_state.ProcessRunning && _state.InGame)
        {
            FlushCurrentPlaytime();
            _state.InGame = false;
            _state.JoinedAtUtc = null;
            _discord.ClearPresence();
        }
        UpdateUiState();
    }

    private void UpdateUiState()
    {
        if (InvokeRequired) { BeginInvoke(UpdateUiState); return; }

        _lblStatusPill.Text = _state.InGame ? "● IN GAME" : (_state.ProcessRunning ? "● CLIENT OPEN" : "● IDLE");
        _lblStatusPill.ForeColor = _state.InGame ? GreenCol : (_state.ProcessRunning ? AccentCyan : TextSub);
        _lblGame.Text = _state.InGame ? _state.GameName : "Not in a game";
        _lblRegion.Text = "Server Region: " + _state.ServerRegion;
        _lblJob.Text = "JobId: " + (string.IsNullOrWhiteSpace(_state.JobId) ? "—" : _state.JobId);
        _lblMem.Text = _state.ProcessRunning ? $"Client RAM: {_state.MemoryMb} MB" : "Client RAM: —";

        string uptimeText = "00:00:00";
        if (_state.JoinedAtUtc.HasValue)
        {
            var span = DateTime.UtcNow - _state.JoinedAtUtc.Value;
            uptimeText = $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}";
        }
        _lblUptime.Text = "Session: " + uptimeText;
        _hud.UpdateText(_state.ServerRegion, uptimeText, _state.MemoryMb);
    }

    private void RefreshBreadcrumbsList()
    {
        _lvBreadcrumbs.Items.Clear();
        foreach (var b in _store.Breadcrumbs)
        {
            var item = new ListViewItem(b.GameName) { Tag = b };
            item.SubItems.Add(b.Region);
            item.SubItems.Add(b.JobId.Length > 12 ? b.JobId[..12] + "…" : b.JobId);
            item.SubItems.Add(b.JoinedAtUtc.ToLocalTime().ToString("HH:mm"));
            _lvBreadcrumbs.Items.Add(item);
        }
    }

    private void RefreshPlaytimeList()
    {
        _lvPlaytime.Items.Clear();
        foreach (var pe in _store.Playtime.Values.OrderByDescending(x => x.TotalSeconds))
        {
            var ts = TimeSpan.FromSeconds(pe.TotalSeconds);
            string fmt = ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}h {ts.Minutes}m" : $"{ts.Minutes}m {ts.Seconds}s";
            var item = new ListViewItem(string.IsNullOrWhiteSpace(pe.Name) ? $"Place #{pe.PlaceId}" : pe.Name) { Tag = pe };
            item.SubItems.Add(pe.PlaceId);
            item.SubItems.Add(fmt);
            item.SubItems.Add(pe.Sessions.ToString());
            item.SubItems.Add(pe.LastPlayedUtc.ToLocalTime().ToString("MMM dd HH:mm"));
            _lvPlaytime.Items.Add(item);
        }
    }

    private void AppendLog(string msg)
    {
        if (InvokeRequired) { BeginInvoke(() => AppendLog(msg)); return; }
        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}\n");
        _logBox.ScrollToCaret();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        FlushCurrentPlaytime();
        _cts.Cancel();
        try { _bridge?.Stop(); } catch { }
        _hotkeys.Dispose();
        _discord.Dispose();
        _hud.Close();
        _crosshair.Close();
        _dimmer.Close();
        _tray.Visible = false;
        base.OnFormClosing(e);
    }
}
