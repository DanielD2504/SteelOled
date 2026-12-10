using System.Drawing.Imaging;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;
using Windows.Media.Control;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace SteelOLED;

public sealed partial class Form1 : Form
{
    private const int WmHotkey = 0x0312;
    private const int SkipNotificationHotkeyId = 0x5A31;
    private const int HeadsetInitialDelaySeconds = 5;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private bool _skipHotkeyRegistered;
    private DateTime _dockOverlayPausedUntil = DateTime.MinValue;
    private sealed class PendingNotification
    {
        public string Message { get; }
        public string Source { get; }
        public string Sender { get; }
        public PendingNotification(string message, string source, string sender) { Message = message; Source = source; Sender = sender; }
    }
    private readonly Label _deviceState = new();
    private readonly Label _modeState = new();
    private readonly TextBox _preview = new();
    private readonly TextBox _track = new();
    private readonly Panel _pageHost = new() { AutoScroll = true };
    private readonly Panel _overviewPage = new();
    private Label? _pageTitle;
    private Label? _pageSubtitle;
    private Label? _themeLabel;
    private Button? _navLayout;
    private Button? _navSettings;
    private Button? _navOverview;
    private readonly ComboBox _themeChoice = new();
    private readonly CompanionSettings _settings = SettingsStore.Load();
    private readonly HashSet<string> _knownApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Snipping Tool", "Discord", "Microsoft Outlook", "Outlook", "Microsoft Teams", "Teams",
        "Mail", "Microsoft Store", "Phone Link", "Google Chrome", "Microsoft Edge", "Firefox"
    };
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 250 };
    private readonly NotifyIcon _tray = new();
    private ToolStripMenuItem? _skipNotificationMenuItem;
    private readonly Queue<PendingNotification> _notificationQueue = new();
    private readonly Icon _appIcon = AppIcon.Create();
    private Apex7Display? _display;
    private ArctisProDisplay? _dock;
    private string? _playing;
    private string? _artist;
    private string? _notification;
    private string? _notificationSource;
    private string? _notificationSender;
    private DateTime _notificationUntil;
    private DateTime _keyboardNotificationUntil;
    private DateTime _dockNotificationUntil;
    private bool _exitRequested;
    private GlobalSystemMediaTransportControlsSessionManager? _mediaManager;
    private UserNotificationListener? _notificationListener;
    private readonly HashSet<uint> _seenNotifications = new();
    private bool _notificationBaselineLoaded;
    private bool _mediaOwnsPlayback;
    private bool _mediaPaused;
    private DateTime _lastMediaActiveUtc = DateTime.MinValue;
    private double? _playbackProgress;
    private bool _isMediaPolling;
    private bool _isNotificationPolling;
    private DateTime _songScrollStarted = DateTime.UtcNow;
    private DateTime _notificationScrollStarted = DateTime.UtcNow;
    private DateTime _nextNotificationPoll = DateTime.MinValue;
    private DateTime _lastDisplayActivityUtc = DateTime.UtcNow;
    private bool _screensBlanked;
    private DateTime _nextBatteryPollUtc = DateTime.MinValue;
    private DateTime _nextDockReconnectUtc = DateTime.MinValue;
    private int _dockWriteFailures;
    private bool _batteryPolling;
    private int? _headsetBatteryBars;
    private string _headsetBatteryState = "waiting for dock";
    private DateTime _lastBatterySuccessUtc = DateTime.MinValue;

    public Form1()
    {
        Text = "Steel OLED Companion";
        Icon = _appIcon;
        Width = 1240;
        Height = 760;
        MinimumSize = new Size(1120, 700);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10f, FontStyle.Regular);
        BackColor = Color.FromArgb(19, 21, 26);
        var rail = new Panel { Dock = DockStyle.Left, Width = 205, Tag = "rail" };
        var brand = new Label { Text = "STEEL\nOLED", Font = new Font("Segoe UI", 17, FontStyle.Bold), AutoSize = true, Location = new Point(24, 25) };
        var brandMark = new Panel { BackColor = Color.FromArgb(72, 190, 179), Bounds = new Rectangle(24, 104, 34, 3), Tag = "accent" };
        var navCaption = new Label { Text = "WORKSPACE", Font = new Font("Segoe UI", 8, FontStyle.Bold), ForeColor = Color.Gray, AutoSize = true, Location = new Point(24, 137) };
        _navOverview = new Button { Text = "▣   Overview", Bounds = new Rectangle(14, 164, 177, 42), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0), Tag = "nav" };
        _navLayout = new Button { Text = "▤   OLED layout", Bounds = new Rectangle(14, 214, 177, 42), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0), Tag = "railButton" };
        _navSettings = new Button { Text = "⚙   Settings", Bounds = new Rectangle(14, 264, 177, 42), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0), Tag = "railButton" };
        var railNote = new Label { Text = "DIRECT USB\nSteelSeries GG not required", Font = new Font("Segoe UI", 8), ForeColor = Color.Gray, AutoSize = true, Location = new Point(24, 560) };
        rail.Controls.AddRange([brand, brandMark, navCaption, _navOverview, _navLayout, _navSettings, railNote]);

        var main = new Panel { Dock = DockStyle.Fill, Tag = "canvas" };
        _pageTitle = new Label { Text = "Overview", Font = new Font("Segoe UI", 24, FontStyle.Bold), AutoSize = true, Location = new Point(30, 18) };
        _pageSubtitle = new Label { Text = "Your displays at a glance", Font = new Font("Segoe UI", 10), ForeColor = Color.Gray, AutoSize = true, Location = new Point(32, 60) };
        _themeLabel = new Label { Text = "ACCENT", Font = new Font("Segoe UI", 8, FontStyle.Bold), ForeColor = Color.Gray, AutoSize = true, Location = new Point(775, 34) };
        _themeChoice.DropDownStyle = ComboBoxStyle.DropDownList;
        _themeChoice.Tag = "themePicker";
        _themeChoice.Items.AddRange(["Steel Teal", "Arctic Blue", "Violet", "Ember", "Rose"]);
        _themeChoice.SetBounds(832, 25, 145, 30);
        var savedTheme = new[] { "Steel Teal", "Arctic Blue", "Violet", "Ember", "Rose" }.Contains(_settings.AccentTheme) ? _settings.AccentTheme : "Steel Teal";
        _themeChoice.SelectedItem = savedTheme;
        _deviceState.SetBounds(20, 48, 690, 25);
        _deviceState.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        _deviceState.AutoEllipsis = true;
        _modeState.SetBounds(20, 78, 690, 36);
        _modeState.Font = new Font("Segoe UI", 10);
        _modeState.Text = "Starting Windows media and notification connections…";
        _modeState.AutoEllipsis = true;
        var deviceCard = CreateCard("CONNECTED DISPLAYS", _deviceState, _modeState);
        deviceCard.SetBounds(30, 10, 710, 145);

        var playLabel = new Label { Text = "Track title or preview text", Font = new Font("Segoe UI", 8, FontStyle.Bold), AutoSize = true, Location = new Point(20, 47) };
        _track.SetBounds(20, 69, 660, 32);
        _track.Text = "Track / artist (preview)";
        var playing = new Button { Text = "Preview now playing", Bounds = new Rectangle(20, 112, 170, 36), Tag = "primary" };
        var idle = new Button { Text = "Clear to idle", Bounds = new Rectangle(200, 112, 125, 36) };
        var playbackCard = CreateCard("NOW PLAYING", playLabel, _track, playing, idle);
        playbackCard.SetBounds(30, 170, 710, 170);

        var notifLabel = new Label { Text = "Message text", Font = new Font("Segoe UI", 8, FontStyle.Bold), AutoSize = true, Location = new Point(20, 47) };
        _preview.SetBounds(20, 69, 660, 32);
        _preview.Text = "Notification preview";
        var send = new Button { Text = "Show notification preview", Bounds = new Rectangle(20, 112, 210, 36), Tag = "primary" };
        var refresh = new Button { Text = "Reconnect displays", Bounds = new Rectangle(240, 112, 170, 36) };
        var notificationCard = CreateCard("NOTIFICATION TEST", notifLabel, _preview, send, refresh);
        notificationCard.SetBounds(30, 360, 710, 170);

        var sideCardTitle = new Label { Text = "ON YOUR OLEDs", Font = new Font("Segoe UI", 9, FontStyle.Bold), AutoSize = true, Location = new Point(18, 18) };
        var keyboardName = new Label { Text = "APEX 7", Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = Color.FromArgb(72, 190, 179), AutoSize = true, Location = new Point(18, 55), Tag = "accentText" };
        var keyboardDesc = new Label { Text = "Notifications and your layout", Font = new Font("Segoe UI", 9), AutoSize = true, Location = new Point(18, 75) };
        var dockName = new Label { Text = "ARCTIS PRO DOCK", Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = Color.FromArgb(72, 190, 179), AutoSize = true, Location = new Point(18, 118), Tag = "accentText" };
        var dockDesc = new Label { Text = "Playback, alerts and headset status", Font = new Font("Segoe UI", 9), AutoSize = true, Location = new Point(18, 138) };
        var sideCard = CreateCard("", sideCardTitle, keyboardName, keyboardDesc, dockName, dockDesc);
        sideCard.SetBounds(745, 10, 220, 180);
        var behaviorTitle = new Label { Text = "SMART DISPLAY\nBEHAVIOR", Font = new Font("Segoe UI", 9, FontStyle.Bold), AutoSize = true, Location = new Point(18, 18) };
        var behaviorDesc = new Label { Text = "Music takes priority on the dock.\nNotifications queue and return to\nyour idle layout automatically.", Font = new Font("Segoe UI", 8), AutoSize = true, Location = new Point(18, 61) };
        var behaviorCard = CreateCard("", behaviorTitle, behaviorDesc);
        behaviorCard.SetBounds(745, 205, 220, 152);
        var settingsShortcut = new Button { Text = "Open settings", Bounds = new Rectangle(18, 42, 160, 30), Tag = "primary" };
        var settingsCard = CreateCard("CUSTOMIZE", settingsShortcut);
        settingsCard.SetBounds(745, 372, 220, 80);
        _overviewPage.Dock = DockStyle.Fill;
        _overviewPage.Tag = "canvas";
        _overviewPage.Controls.AddRange([deviceCard, playbackCard, notificationCard, sideCard, behaviorCard, settingsCard]);
        _pageHost.SetBounds(0, 82, 995, 650);
        _pageHost.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        _pageHost.Controls.Add(_overviewPage);
        main.Controls.AddRange([_pageTitle!, _pageSubtitle!, _themeLabel, _themeChoice, _pageHost]);
        Controls.Add(main);
        Controls.Add(rail);
        try { if (!File.Exists(SettingsStore.FilePath)) SettingsStore.Save(_settings); } catch { }
        UiTheme.Apply(this, _settings.DarkMode);
        StyleDashboard(this, _settings.DarkMode, _settings.AccentTheme);
        _themeChoice.SelectedIndexChanged += (_, _) =>
        {
            _settings.AccentTheme = _themeChoice.SelectedItem?.ToString() ?? "Steel Teal";
            try { SettingsStore.Save(_settings); } catch { }
            StyleDashboard(this, _settings.DarkMode, _settings.AccentTheme);
            if (_navOverview is not null) _navOverview.ForeColor = AccentColor(_settings.AccentTheme);
        };
        playing.Click += (_, _) => { SetNowPlaying(string.IsNullOrWhiteSpace(_track.Text) ? "Now playing" : _track.Text.Trim(), null); RenderScreens(); };
        send.Click += (_, _) => SendPreview();
        idle.Click += (_, _) => { SetNowPlaying(null, null); _notification = null; _notificationSource = null; _notificationSender = null; _notificationQueue.Clear(); _notificationUntil = DateTime.MinValue; _keyboardNotificationUntil = DateTime.MinValue; _dockNotificationUntil = DateTime.MinValue; RenderScreens(); };
        settingsShortcut.Click += (_, _) => ShowSettingsPage();
        _navOverview.Click += (_, _) => ShowOverviewPage();
        _navSettings.Click += (_, _) => ShowSettingsPage();
        _navLayout.Click += (_, _) => ShowLayoutPage();
        refresh.Click += (_, _) => Connect();
        _clock.Tick += async (_, _) =>
        {
            await PollMediaAsync();
            if (DateTime.Now >= _nextNotificationPoll)
            {
                _nextNotificationPoll = DateTime.Now.AddSeconds(1);
                await PollNotificationsAsync();
            }
            if (_dock is not null && !_batteryPolling && DateTime.UtcNow >= _nextBatteryPollUtc)
            {
                _nextBatteryPollUtc = DateTime.UtcNow.AddSeconds(30);
                _batteryPolling = true;
                _ = PollHeadsetBatteryAsync();
            }
            RenderScreens();
        };
        Shown += async (_, _) =>
        {
            Connect();
            await StartLiveSourcesAsync();
            RegisterSkipHotkey();
            _clock.Start();
        };
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Open Steel OLED Companion", null, (_, _) => RestoreWindow());
        _skipNotificationMenuItem = new ToolStripMenuItem($"Skip notification  ({FormatSkipHotkey()})", null, (_, _) => SkipNotification());
        trayMenu.Items.Add(_skipNotificationMenuItem);
        trayMenu.Items.Add("Pause dock display writes for 30 seconds", null, (_, _) => PauseDockOverlay());
        trayMenu.Items.Add("Open dock diagnostics", null, (_, _) => DockDiagnostics.Open());
        trayMenu.Items.Add("Exit", null, (_, _) => { _exitRequested = true; Close(); });
        _tray.Icon = _appIcon;
        _tray.Text = "Steel OLED Companion";
        _tray.ContextMenuStrip = trayMenu;
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => RestoreWindow();
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) Hide(); };
        FormClosing += (_, e) =>
        {
            if (!_exitRequested && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                _tray.BalloonTipTitle = "Steel OLED Companion";
                _tray.BalloonTipText = "Still running in the system tray.";
                _tray.ShowBalloonTip(1500);
            }
        };
        FormClosed += (_, _) =>
        {
            _clock.Stop();
            if (_skipHotkeyRegistered) UnregisterHotKey(Handle, SkipNotificationHotkeyId);
            _display?.Dispose(); _dock?.Dispose(); _tray.Visible = false; _tray.Dispose(); _appIcon.Dispose();
        };
    }

    private static Panel CreateCard(string heading, params Control[] content)
    {
        var panel = new Panel { BackColor = Color.FromArgb(30, 33, 40), Tag = "card", BorderStyle = BorderStyle.None, Padding = new Padding(2) };
        if (!string.IsNullOrWhiteSpace(heading))
            panel.Controls.Add(new Label { Text = heading, Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = Color.FromArgb(155, 163, 176), AutoSize = true, Location = new Point(20, 16) });
        panel.Controls.AddRange(content);
        RoundedCorners.Apply(panel, 14);
        return panel;
    }

    private static Color AccentColor(string theme) => theme switch
    {
        "Arctic Blue" => Color.FromArgb(73, 164, 235),
        "Violet" => Color.FromArgb(165, 116, 255),
        "Ember" => Color.FromArgb(255, 143, 77),
        "Rose" => Color.FromArgb(242, 102, 150),
        _ => Color.FromArgb(72, 205, 177)
    };

    private static void StyleDashboard(Control parent, bool dark, string theme)
    {
        var canvas = dark ? Color.FromArgb(19, 21, 26) : Color.FromArgb(244, 246, 248);
        var card = dark ? Color.FromArgb(31, 35, 44) : Color.White;
        var rail = dark ? Color.FromArgb(15, 18, 24) : Color.FromArgb(232, 235, 239);
        var accent = AccentColor(theme);
        var accentSurface = Color.FromArgb(accent.R / 4, accent.G / 4, accent.B / 4);
        foreach (Control control in parent.Controls)
        {
            if (control.Tag is string tag)
            {
                if (tag == "card") { control.BackColor = card; control.ForeColor = dark ? Color.FromArgb(238, 241, 246) : Color.FromArgb(35, 42, 48); }
                else if (tag == "rail") control.BackColor = rail;
                else if (tag == "canvas") control.BackColor = canvas;
                else if (tag == "nav") { control.BackColor = dark ? accentSurface : Color.FromArgb(222, 237, 234); control.ForeColor = accent; }
                else if (tag == "accent") control.BackColor = accent;
                else if (tag == "accentText") control.ForeColor = accent;
                else if (tag == "themePicker")
                {
                    control.BackColor = dark ? Color.FromArgb(28, 31, 38) : Color.White;
                    control.ForeColor = dark ? Color.FromArgb(239, 242, 247) : Color.FromArgb(35, 42, 48);
                }
                else if (tag is "primary" or "railButton")
                {
                    control.BackColor = tag == "primary" ? Color.FromArgb(Math.Max(0, accent.R * 2 / 3), Math.Max(0, accent.G * 2 / 3), Math.Max(0, accent.B * 2 / 3)) : rail;
                    control.ForeColor = dark ? Color.FromArgb(232, 235, 242) : Color.FromArgb(35, 42, 48);
                    if (control is Button button)
                    {
                        button.FlatStyle = FlatStyle.Flat;
                        button.UseVisualStyleBackColor = false;
                        button.FlatAppearance.BorderSize = 0;
                        button.FlatAppearance.MouseOverBackColor = tag == "primary"
                            ? accentSurface
                            : (dark ? Color.FromArgb(43, 47, 56) : Color.FromArgb(222, 227, 233));
                    }
                }
            }
            if (control is Button roundedButton) RoundedCorners.Apply(roundedButton, 9);
            if (control is Panel panel && panel.Tag as string == "card") RoundedCorners.Apply(panel, 14);
            if (control is TextBox textBox)
            {
                textBox.BorderStyle = BorderStyle.FixedSingle;
                textBox.BackColor = dark ? Color.FromArgb(22, 25, 31) : Color.FromArgb(248, 249, 251);
                textBox.ForeColor = dark ? Color.FromArgb(238, 241, 246) : Color.FromArgb(35, 42, 48);
            }
            if (control is Label label && label.ForeColor == Color.Gray)
                label.ForeColor = dark ? Color.FromArgb(155, 163, 176) : Color.FromArgb(101, 110, 120);
            if (control is ComboBox combo)
            {
                combo.FlatStyle = FlatStyle.Flat;
                if (combo.Tag as string == "themePicker") { combo.BackColor = dark ? Color.FromArgb(28, 31, 38) : Color.White; combo.ForeColor = dark ? Color.White : Color.Black; }
            }
            StyleDashboard(control, dark, theme);
        }
    }

    private void ShowOverviewPage()
    {
        ClearHostedPage();
        _overviewPage.Dock = DockStyle.Fill;
        _pageHost.Controls.Add(_overviewPage);
        SetPageHeader("Overview", "Your displays at a glance");
        SelectNavigation(_navOverview);
    }

    private void ShowLayoutPage()
    {
        ClearHostedPage();
        var editor = new LayoutEditorDialog(_settings.ScreenElements, _settings.DarkMode, embedded: true);
        editor.TopLevel = false;
        editor.FormBorderStyle = FormBorderStyle.None;
        editor.Location = new Point(0, 12);
        editor.LayoutCommitted += elements =>
        {
            _settings.ScreenElements = elements;
            try { SettingsStore.Save(_settings); RenderScreens(); }
            catch (Exception ex) { MessageBox.Show(this, "Could not save the OLED layout: " + ex.Message, "OLED layout", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        };
        editor.CancelRequested += (_, _) => ShowOverviewPage();
        _pageHost.AutoScrollMinSize = new Size(editor.Width, editor.Height + 24);
        _pageHost.Controls.Add(editor);
        editor.Show();
        StyleDashboard(editor, _settings.DarkMode, _settings.AccentTheme);
        SetPageHeader("OLED layout", "Drag, align, add, and remove elements on either display");
        SelectNavigation(_navLayout);
    }

    private void ShowSettingsPage()
    {
        ClearHostedPage();
        var page = new SettingsDialog(_settings, GetAppSuggestions());
        page.TopLevel = false;
        page.FormBorderStyle = FormBorderStyle.None;
        page.Location = new Point(0, 0);
        page.Saved += (_, _) =>
        {
            StyleDashboard(this, _settings.DarkMode, _settings.AccentTheme);
            RegisterSkipHotkey();
            RenderScreens();
            _themeChoice.SelectedItem = new[] { "Steel Teal", "Arctic Blue", "Violet", "Ember", "Rose" }.Contains(_settings.AccentTheme) ? _settings.AccentTheme : "Steel Teal";
        };
        page.CancelRequested += (_, _) => ShowOverviewPage();
        _pageHost.AutoScrollMinSize = page.Size;
        _pageHost.Controls.Add(page);
        page.Show();
        StyleDashboard(page, _settings.DarkMode, _settings.AccentTheme);
        SetPageHeader("Settings", "Tune animation, notifications, display behavior, and protection");
        SelectNavigation(_navSettings);
    }

    private void ClearHostedPage()
    {
        foreach (Control control in _pageHost.Controls.Cast<Control>().Where(control => control != _overviewPage).ToArray())
            control.Dispose();
        _pageHost.Controls.Clear();
    }

    private void SetPageHeader(string title, string subtitle)
    {
        if (_pageTitle is not null) _pageTitle.Text = title;
        if (_pageSubtitle is not null) _pageSubtitle.Text = subtitle;
        _themeChoice.Visible = title == "Overview";
        if (_themeLabel is not null) _themeLabel.Visible = title == "Overview";
    }

    private void SelectNavigation(Button? selected)
    {
        foreach (var button in new[] { _navOverview, _navLayout, _navSettings })
        {
            if (button is null) continue;
            var active = button == selected;
            button.Tag = active ? "nav" : "railButton";
        }
        StyleDashboard(this, _settings.DarkMode, _settings.AccentTheme);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmHotkey && message.WParam.ToInt32() == SkipNotificationHotkeyId)
            SkipNotification();
        base.WndProc(ref message);
    }

    private void SkipNotification()
    {
        if (_notification is null && _notificationQueue.Count == 0) return;
        _notificationUntil = DateTime.MinValue;
        _keyboardNotificationUntil = DateTime.MinValue;
        _dockNotificationUntil = DateTime.MinValue;
        AdvanceNotificationQueue();
        RenderScreens();
    }

    private void PauseDockOverlay()
    {
        _dockOverlayPausedUntil = DateTime.Now.AddSeconds(30);
        _dockNotificationUntil = DateTime.MinValue;
        RenderScreens();
        _tray.BalloonTipTitle = "Dock display paused";
        _tray.BalloonTipText = "Custom OLED updates will resume in 30 seconds.";
        _tray.ShowBalloonTip(1200);
    }

    private void RegisterSkipHotkey()
    {
        if (_skipNotificationMenuItem is not null)
            _skipNotificationMenuItem.Text = $"Skip notification  ({FormatSkipHotkey()})";
        if (_skipHotkeyRegistered) UnregisterHotKey(Handle, SkipNotificationHotkeyId);
        var modifiers = (uint)(_settings.SkipHotkeyModifiers & 0x0F);
        _skipHotkeyRegistered = RegisterHotKey(Handle, SkipNotificationHotkeyId, modifiers, (uint)_settings.SkipHotkeyKeyCode);
        if (!_skipHotkeyRegistered)
        {
            _tray.BalloonTipTitle = "Shortcut unavailable";
            _tray.BalloonTipText = $"{FormatSkipHotkey()} is already in use. Choose another shortcut in Settings.";
            _tray.ShowBalloonTip(2500);
        }
    }

    private string FormatSkipHotkey()
    {
        var modifiers = _settings.SkipHotkeyModifiers;
        var parts = new List<string>();
        if ((modifiers & 0x02) != 0) parts.Add("Ctrl");
        if ((modifiers & 0x01) != 0) parts.Add("Alt");
        if ((modifiers & 0x04) != 0) parts.Add("Shift");
        if ((modifiers & 0x08) != 0) parts.Add("Win");
        parts.Add(((Keys)_settings.SkipHotkeyKeyCode).ToString());
        return string.Join("+", parts);
    }

    private void RestoreWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private IEnumerable<string> GetAppSuggestions()
    {
        foreach (var name in _knownApps) yield return name;
        foreach (var folder in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        })
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;
            IEnumerable<string> shortcuts;
            try { shortcuts = Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories).ToArray(); }
            catch { continue; }
            foreach (var shortcut in shortcuts) yield return Path.GetFileNameWithoutExtension(shortcut);
        }
    }

    private async Task StartLiveSourcesAsync()
    {
        try
        {
            _mediaManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
            _modeState.Text = "Windows media connected · starting notification access…";
        }
        catch (Exception ex)
        {
            _modeState.Text = "Windows media source unavailable: " + ex.Message;
        }

        try
        {
            _notificationListener = UserNotificationListener.Current;
            var access = _notificationListener.GetAccessStatus();
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                MessageBox.Show(this,
                    "Steel OLED Companion needs Windows permission to read notifications so it can show alerts from your apps on the OLEDs. It does not dismiss or modify notifications.",
                    "Allow notification display", MessageBoxButtons.OK, MessageBoxIcon.Information);
                access = await _notificationListener.RequestAccessAsync().AsTask();
            }
            _modeState.Text = access == UserNotificationListenerAccessStatus.Allowed
                ? "Live media and Windows app notifications connected."
                : "Media connected · allow Steel OLED Companion in Windows notification access settings for alerts.";
        }
        catch (Exception ex)
        {
            _modeState.Text = "Windows notification access needs the packaged app and permission: " + ex.Message;
        }
    }

    private async Task PollMediaAsync()
    {
        if (_isMediaPolling || _mediaManager is null) return;
        _isMediaPolling = true;
        try
        {
            try
            {
                var currentSession = _mediaManager.GetCurrentSession();
                var currentStatus = currentSession?.GetPlaybackInfo()?.PlaybackStatus;
                var sessions = _mediaManager.GetSessions().ToArray();
                var session = currentStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                    ? currentSession
                    : sessions.FirstOrDefault(item => item.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                      ?? currentSession
                      ?? sessions.FirstOrDefault();
                var status = session?.GetPlaybackInfo()?.PlaybackStatus;
                if (session is not null && status is GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                {
                    var info = await session.TryGetMediaPropertiesAsync().AsTask();
                    var artist = info.Artist?.Trim();
                    SetNowPlaying(info.Title?.Trim(), artist);
                    _mediaPaused = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
                    if (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        _lastMediaActiveUtc = DateTime.UtcNow;
                    else if (_lastMediaActiveUtc == DateTime.MinValue)
                        _lastMediaActiveUtc = DateTime.UtcNow;
                    var timeline = session.GetTimelineProperties();
                    var duration = (timeline.EndTime - timeline.StartTime).TotalSeconds;
                    var position = (timeline.Position - timeline.StartTime).TotalSeconds;
                    _playbackProgress = duration > 0 ? Math.Min(1, Math.Max(0, position / duration)) : null;
                    _mediaOwnsPlayback = true;
                }
            }
            catch { /* A player session can disappear between polls. */ }
            if (_mediaOwnsPlayback && _lastMediaActiveUtc != DateTime.MinValue &&
                DateTime.UtcNow - _lastMediaActiveUtc >= TimeSpan.FromSeconds(_settings.MusicStopIdleSeconds))
            {
                SetNowPlaying(null, null);
                _mediaPaused = false;
                _playbackProgress = null;
                _mediaOwnsPlayback = false;
            }
        }
        finally { _isMediaPolling = false; }
    }

    private async Task PollNotificationsAsync()
    {
        if (_isNotificationPolling || _notificationListener is null) return;
        _isNotificationPolling = true;
        try
        {
            try
            {
                if (_notificationListener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed) return;
                var current = await _notificationListener.GetNotificationsAsync(NotificationKinds.Toast).AsTask();
                var notifications = current.ToArray();
                foreach (var item in notifications)
                {
                    var appName = item.AppInfo?.DisplayInfo?.DisplayName ?? item.AppInfo?.Id;
                    if (!string.IsNullOrWhiteSpace(appName)) _knownApps.Add(appName!);
                }
                if (!_notificationBaselineLoaded)
                {
                    foreach (var item in notifications) _seenNotifications.Add(item.Id);
                    _notificationBaselineLoaded = true;
                    return;
                }

                foreach (var item in notifications.OrderBy(n => n.CreationTime))
                {
                    if (!_seenNotifications.Add(item.Id)) continue;
                    var binding = item.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                    var parts = binding?.GetTextElements()?.Select(element => element.Text).Where(text => !string.IsNullOrWhiteSpace(text)).ToArray() ?? Array.Empty<string>();
                    var appName = item.AppInfo?.DisplayInfo?.DisplayName ?? item.AppInfo?.Id ?? "APP";
                    var appId = item.AppInfo?.Id ?? "";
                    var isDiscord = IsDiscord(appName, appId);
                    var (message, sender, context) = FormatNotification(parts, isDiscord, appName);
                    if (!string.IsNullOrWhiteSpace(message))
                    {
                        if (IsIgnoredApp(appName, appId)) continue;
                        ShowNotification(message, context, sender);
                    }
                }
                _seenNotifications.IntersectWith(notifications.Select(item => item.Id));
            }
            catch { /* Notification access can be revoked at any time. */ }
        }
        finally { _isNotificationPolling = false; }
    }

    private void ShowNotification(string message, string source, string sender)
    {
        if (_notificationQueue.Count < 50)
            _notificationQueue.Enqueue(new PendingNotification(message, source, sender));
        _lastDisplayActivityUtc = DateTime.UtcNow;
        AdvanceNotificationQueue();
    }

    private void AdvanceNotificationQueue()
    {
        var now = DateTime.Now;
        if (_notification is not null && _notificationUntil > now) return;
        _notification = null;
        _notificationSource = null;
        _notificationSender = null;
        _keyboardNotificationUntil = DateTime.MinValue;
        _dockNotificationUntil = DateTime.MinValue;
        if (_notificationQueue.Count == 0) return;
        var next = _notificationQueue.Dequeue();
        _notification = next.Message;
        _notificationSource = next.Source;
        _notificationSender = next.Sender;
        _notificationScrollStarted = DateTime.UtcNow;
        _lastDisplayActivityUtc = DateTime.UtcNow;
        var keyboardSender = (string.IsNullOrWhiteSpace(next.Sender) ? next.Source : next.Sender) + ":";
        var estimatedWidth = Math.Max(MeasureKeyboardTextWidth(keyboardSender), MeasureKeyboardTextWidth(next.Message));
        var keyboardReadingSeconds = EstimateNotificationReadingSeconds(keyboardSender, next.Message);
        var keyboardScrollSeconds = GetScrollRevealSeconds(estimatedWidth, 122, _settings.NotificationScrollSpeedPixelsPerSecond);
        if (keyboardScrollSeconds > 0)
            keyboardReadingSeconds = Math.Max(keyboardReadingSeconds, Math.Max(_settings.NotificationMinimumSeconds, keyboardScrollSeconds));
        var readingSeconds = keyboardReadingSeconds;
        _keyboardNotificationUntil = now.AddSeconds(readingSeconds);
        var dockSenderWidth = MeasureDockTextWidth(keyboardSender, 15, true);
        var dockAppWidth = MeasureDockTextWidth(next.Source, 9, false);
        var dockBatteryTitleWidth = _headsetBatteryBars.HasValue && !_settings.HideDockBatteryDuringNotifications
            ? 119 - _settings.BatteryIconWidth
            : 122;
        var dockScrollSeconds = Math.Max(
            GetScrollRevealSeconds(dockSenderWidth, dockBatteryTitleWidth, _settings.NotificationScrollSpeedPixelsPerSecond),
            GetScrollRevealSeconds(dockAppWidth, 122, _settings.NotificationScrollSpeedPixelsPerSecond));
        var dockReadingSeconds = EstimateNotificationReadingSeconds(keyboardSender, next.Source);
        if (dockScrollSeconds > 0)
            dockReadingSeconds = Math.Max(dockReadingSeconds, Math.Max(_settings.DockNotificationMinimumSeconds, dockScrollSeconds));
        _dockNotificationUntil = now.AddSeconds(dockReadingSeconds);
        _notificationUntil = now.AddSeconds(Math.Max(readingSeconds, dockReadingSeconds));
    }

    private static double EstimateNotificationReadingSeconds(params string[] lines)
    {
        var wordCount = lines.Sum(line => (line ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);
        // About 2 seconds for a short alert, then scale up gently with its word count.
        return Math.Min(60, Math.Max(2, 1.4 + wordCount * 0.4));
    }

    private static double GetScrollRevealSeconds(double textWidth, double viewWidth, int speedPixelsPerSecond)
    {
        if (textWidth <= viewWidth) return 0;
        return 1 + (textWidth - viewWidth) / Math.Max(1, speedPixelsPerSecond);
    }

    private static double MeasureDockTextWidth(string text, float size, bool bold)
    {
        using var bitmap = new Bitmap(1, 1);
        using var graphics = Graphics.FromImage(bitmap);
        using var font = new Font(bold ? "Segoe UI" : "Consolas", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        return graphics.MeasureString(text, font).Width;
    }

    private static double MeasureKeyboardTextWidth(string text)
    {
        using var bitmap = new Bitmap(1, 1);
        using var graphics = Graphics.FromImage(bitmap);
        using var font = new Font("Segoe UI", 12, FontStyle.Bold, GraphicsUnit.Pixel);
        return graphics.MeasureString(text, font).Width;
    }

    private static bool IsDiscord(string appName, string appId) =>
        appName.IndexOf("discord", StringComparison.OrdinalIgnoreCase) >= 0 ||
        appId.IndexOf("discord", StringComparison.OrdinalIgnoreCase) >= 0;

    private static (string Message, string Sender, string Context) FormatNotification(string[] parts, bool isDiscord, string appName)
    {
        if (!isDiscord)
        {
            if (parts.Length >= 2) return (string.Join(" ", parts.Skip(1)), parts[0], appName);
            return (parts.FirstOrDefault() ?? "", appName, appName);
        }
        if (parts.Length >= 3)
        {
            var body = string.Join(" ", parts.Skip(1).Take(parts.Length - 2));
            return (body, parts[0], appName);
        }
        if (parts.Length == 2) return (parts[1], parts[0], appName);
        return (parts.FirstOrDefault() ?? "", appName, appName);
    }

    private void SetNowPlaying(string? title, string? artist)
    {
        if (!string.Equals(_playing, title, StringComparison.Ordinal) || !string.Equals(_artist, artist, StringComparison.Ordinal))
        {
            _songScrollStarted = DateTime.UtcNow;
            _lastDisplayActivityUtc = DateTime.UtcNow;
        }
        _playing = title;
        _artist = artist;
    }

    private static long GetScrollOffset(DateTime started, int speed)
    {
        var elapsed = (DateTime.UtcNow - started).TotalMilliseconds - 1000;
        return elapsed <= 0 ? 0 : (long)(elapsed * speed / 1000.0);
    }

    private bool IsIgnoredApp(string appName, string appId) =>
        _settings.IgnoredApps.Any(filter => !string.IsNullOrWhiteSpace(filter) && (
            appName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
            appId.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0));

    private void Connect()
    {
        _display?.Dispose();
        _dock?.Dispose();
        _display = Apex7Display.TryOpen();
        _dock = ArctisProDisplay.TryOpen();
        _screensBlanked = false;
        _headsetBatteryState = _dock is null ? "waiting for dock" : "checking headset";
        _nextBatteryPollUtc = _dock is null
            ? DateTime.MinValue
            : DateTime.UtcNow.AddSeconds(HeadsetInitialDelaySeconds);
        _lastBatterySuccessUtc = DateTime.MinValue;
        _headsetBatteryBars = null;
        UpdateDeviceStatusText();
        _deviceState.ForeColor = _display is null && _dock is null
            ? Color.DarkOrange
            : _settings.DarkMode ? Color.LightGreen : Color.DarkGreen;
        RenderScreens();
    }

    private void RenderScreens()
    {
        AdvanceNotificationQueue();
        TryReconnectDock();
        var nowUtc = DateTime.UtcNow;
        var shouldBlank = _settings.IdleBlankMinutes > 0 && _playing is null && _notification is null && _notificationQueue.Count == 0 &&
                          nowUtc - _lastDisplayActivityUtc >= TimeSpan.FromMinutes(_settings.IdleBlankMinutes);
        var shiftStep = (int)(DateTime.Now.TimeOfDay.TotalSeconds / 30) % 4;
        var shiftX = shiftStep is 1 or 2 ? 1 : 0;
        var shiftY = shiftStep is 2 or 3 ? 1 : 0;
        // Keep the transmitter layout anchored. Its display can show split/clipped glyphs
        // when the complete frame is moved between pixel positions during repeated updates.
        const int dockShiftX = 0, dockShiftY = 0;
        if (shouldBlank)
        {
            if (!_screensBlanked)
            {
                try { _display?.Show(new ScreenFrame { Device = "Keyboard", Scene = "Idle" }, shiftX, shiftY, true); } catch { }
                if (DateTime.Now >= _dockOverlayPausedUntil)
                    try { _dock?.Show(new ScreenFrame { Device = "Dock", Scene = "Idle" }, dockShiftX, dockShiftY, true); } catch { }
                _screensBlanked = true;
            }
            return;
        }
        _screensBlanked = false;
        var time = DateTime.Now.ToString("HH:mm");
        var date = DateTime.Now.ToString("ddd  dd MMM yyyy");
        // Move the complete layout by a few pixels every 30 seconds to reduce static OLED wear.
        // Each new title or notification begins at the start and pauses briefly before scrolling.
        var songOffset = GetScrollOffset(_songScrollStarted, _settings.SongScrollSpeedPixelsPerSecond);
        var notificationOffset = GetScrollOffset(_notificationScrollStarted, _settings.NotificationScrollSpeedPixelsPerSecond);
        if (_display is not null)
        {
            var showingNotification = _settings.ShowNotificationsOnKeyboard && _notification is not null && _keyboardNotificationUntil > DateTime.Now;
            var keyboardScene = showingNotification ? "Notification" : _playing is not null ? "Music" : "Idle";
            var keyboardBatteryBars = !showingNotification && _playing is not null && _settings.ShowKeyboardBatteryDuringMusic
                ? _headsetBatteryBars
                : null;
            var keyboardText = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Clock"] = time, ["Date"] = date,
                ["Sender"] = (_notificationSender ?? _notificationSource ?? "APP") + ":",
                ["Message"] = _notification ?? "", ["App"] = _notificationSource ?? "APP",
                ["Title"] = _playing ?? "", ["Artist"] = _artist ?? ""
            };
            var keyboardFrame = new ScreenFrame
            {
                Device = "Keyboard", Scene = keyboardScene,
                Elements = ScreenLayoutDefaults.For(_settings, "Keyboard", keyboardScene),
                Text = keyboardText, BatteryBars = keyboardBatteryBars,
                HeadlineOffset = showingNotification ? notificationOffset : songOffset,
                DetailOffset = showingNotification ? notificationOffset : songOffset
            };
            try
            {
                _display.Show(keyboardFrame, shiftX, shiftY);
            }
            catch (Exception ex) { _deviceState.Text = $"Keyboard display write failed: {ex.Message}"; }
        }
        if (_dock is null || DateTime.Now < _dockOverlayPausedUntil) return;
        try
        {
            var showingDockNotification = _settings.ShowNotificationsOnDock && _notification is not null && _dockNotificationUntil > DateTime.Now;
            var showingDockMusic = !showingDockNotification && _settings.ShowNowPlayingOnDock && !string.IsNullOrWhiteSpace(_playing);
            int? dockBatteryBars = _headsetBatteryBars;
            if ((showingDockNotification && _settings.HideDockBatteryDuringNotifications) ||
                (showingDockMusic && _settings.HideDockBatteryDuringMusic))
                dockBatteryBars = null;

            var dockScene = showingDockNotification ? "Notification" : showingDockMusic ? "Music" : "Idle";
            var artistLine = string.IsNullOrWhiteSpace(_artist) ? "Unknown artist" : _artist!;
            if (_mediaPaused && showingDockMusic) artistLine = "PAUSED · " + artistLine;
            var dockFrame = new ScreenFrame
            {
                Device = "Dock", Scene = dockScene,
                Elements = ScreenLayoutDefaults.For(_settings, "Dock", dockScene),
                Text = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Clock"] = time, ["Date"] = date,
                    ["Sender"] = (_notificationSender ?? _notificationSource ?? "APP") + ":",
                    ["App"] = _notificationSource ?? "APP", ["Message"] = _notification ?? "",
                    ["Title"] = _playing ?? "Now playing", ["Artist"] = artistLine
                },
                BatteryBars = dockBatteryBars,
                Progress = showingDockMusic ? _playbackProgress : null,
                HeadlineOffset = showingDockNotification ? notificationOffset : songOffset,
                DetailOffset = showingDockNotification ? notificationOffset : songOffset
            };
            _dock.Show(dockFrame, dockShiftX, dockShiftY);
            if (_dockWriteFailures != 0)
            {
                _dockWriteFailures = 0;
                if (_deviceState.Text.StartsWith("Dock write failed", StringComparison.Ordinal)) UpdateDeviceStatusText();
            }
        }
        catch (Exception ex)
        {
            var win32 = ex as System.ComponentModel.Win32Exception;
            var errorText = win32 is null ? ex.Message : $"Win32 {win32.NativeErrorCode}: {new System.ComponentModel.Win32Exception(win32.NativeErrorCode).Message}";
            _dockWriteFailures++;
            DockDiagnostics.Write($"UI dock write failure {_dockWriteFailures}/3: {ex}");
            if (_dockWriteFailures < 3)
            {
                _deviceState.Text = $"Dock write hiccup ({_dockWriteFailures}/3); retrying: {errorText}";
            }
            else
            {
                _deviceState.Text = $"Dock write failed; reconnecting: {errorText}";
                _dock?.Dispose();
                _dock = null;
                _dockWriteFailures = 0;
                _nextDockReconnectUtc = DateTime.UtcNow.AddSeconds(5);
            }
        }
    }

    private void TryReconnectDock()
    {
        if (_dock is not null || DateTime.UtcNow < _nextDockReconnectUtc) return;
        _nextDockReconnectUtc = DateTime.UtcNow.AddSeconds(3);
        try
        {
            _dock = ArctisProDisplay.TryOpen();
            if (_dock is null) return;
            DockDiagnostics.Write("Dock reconnected by the app.");
            _headsetBatteryState = "checking headset";
            _nextBatteryPollUtc = DateTime.UtcNow.AddSeconds(HeadsetInitialDelaySeconds);
            UpdateDeviceStatusText();
        }
        catch { /* Try again on the next reconnect interval. */ }
    }

    private void SendPreview()
    {
        if (_display is null && _dock is null) { Connect(); return; }
        ShowNotification(string.IsNullOrWhiteSpace(_preview.Text) ? "Notification preview" : _preview.Text.Trim(), "PREVIEW", "PREVIEW");
        RenderScreens();
    }

    private async Task PollHeadsetBatteryAsync()
    {
        try
        {
            var reading = await Task.Run(() => ArctisProDisplay.ReadHeadsetBattery());
            if (IsDisposed || Disposing) return;
            if (reading.HasValue && reading.Value.HeadsetOffline)
            {
                _headsetBatteryBars = null;
                _lastBatterySuccessUtc = DateTime.MinValue;
                _headsetBatteryState = "headset off";
            }
            else if (reading.HasValue && reading.Value.Bars.HasValue)
            {
                var bars = reading.Value.Bars.Value;
                _headsetBatteryBars = bars;
                _lastBatterySuccessUtc = DateTime.UtcNow;
                _headsetBatteryState = $"headset online · battery {bars}/4 bars";
            }
            else
            {
                // A missed first response is often transient. Retry shortly
                // instead of leaving the gauge absent until the next 30s poll.
                _nextBatteryPollUtc = DateTime.UtcNow.AddSeconds(2);
                if (_lastBatterySuccessUtc != DateTime.MinValue && DateTime.UtcNow - _lastBatterySuccessUtc > TimeSpan.FromSeconds(65))
                {
                    _headsetBatteryBars = null;
                    _lastBatterySuccessUtc = DateTime.MinValue;
                }
                _headsetBatteryState = _headsetBatteryBars.HasValue
                    ? $"headset battery {_headsetBatteryBars}/4 · retrying read"
                    : "headset status unavailable · retrying";
            }
            if (IsHandleCreated) BeginInvoke((Action)(() =>
            {
                UpdateDeviceStatusText();
                RenderScreens();
            }));
        }
        catch
        {
            _nextBatteryPollUtc = DateTime.UtcNow.AddSeconds(2);
            if (_lastBatterySuccessUtc != DateTime.MinValue && DateTime.UtcNow - _lastBatterySuccessUtc > TimeSpan.FromSeconds(65))
            {
                _headsetBatteryBars = null;
                _lastBatterySuccessUtc = DateTime.MinValue;
            }
            _headsetBatteryState = _headsetBatteryBars.HasValue ? "battery read failed · keeping last reading" : "battery read failed";
            if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)UpdateDeviceStatusText);
        }
        finally { _batteryPolling = false; }
    }

    private void UpdateDeviceStatusText()
    {
        _deviceState.Text = $"Apex: {(_display is null ? "not found" : "USB connected")}  ·  Dock: {(_dock is null ? "not found" : "USB connected")}  ·  {_headsetBatteryState}";
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}

/// <summary>Direct USB OLED writer for Apex 7 and compatible Apex 128×40 displays.</summary>
internal sealed class Apex7Display : IDisposable
{
    private const ushort VendorId = 0x1038;
    private const ushort ProductId = 0x1612;
    private const int HidFeatureReportLength = 643;
    private readonly SafeFileHandle _handle;

    private Apex7Display(SafeFileHandle handle) => _handle = handle;

    public static Apex7Display? TryOpen()
    {
        HidD_GetHidGuid(out var hidGuid);
        var set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == INVALID_HANDLE_VALUE) return null;
        try
        {
            var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref iface); index++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out var required, IntPtr.Zero);
                if (required <= 0) continue;
                var detail = Marshal.AllocHGlobal(required);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref iface, detail, required, out _, IntPtr.Zero)) continue;
                    var path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                    if (string.IsNullOrWhiteSpace(path) || path.IndexOf($"vid_{VendorId:x4}&pid_{ProductId:x4}", StringComparison.OrdinalIgnoreCase) < 0 ||
                        path.IndexOf("mi_01", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    var handle = CreateFile(path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (!handle.IsInvalid) return new Apex7Display(handle);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return null;
    }

    public void Show(ScreenFrame frame, int shiftX, int shiftY, bool blank = false)
    {
        using var bitmap = new Bitmap(128, 40, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Black);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
            if (!blank) ScreenLayoutRenderer.Draw(g, 128, 40, frame, shiftX, shiftY);
        }

        var pixels = new byte[640];
        var data = bitmap.LockBits(new Rectangle(0, 0, 128, 40), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[128 * 4];
            for (var y = 0; y < 40; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (var x = 0; x < 128; x++)
                {
                    if (row[x * 4 + 2] > 80)
                        pixels[y * 16 + x / 8] |= (byte)(0x80 >> (x % 8));
                }
            }
        }
        finally { bitmap.UnlockBits(data); }

        var report = new byte[HidFeatureReportLength];
        report[0] = 0; // report ID
        report[1] = 0x61; // Apex OLED bitmap command
        Buffer.BlockCopy(pixels, 0, report, 2, pixels.Length);
        if (!HidD_SetFeature(_handle, report, report.Length))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "The Apex 7 rejected its OLED update.");
    }

    private static void DrawScrollingLine(Graphics g, string value, Font font, Brush brush, RectangleF bounds, long offset)
    {
        var clean = new string((value ?? "").Where(c => !char.IsControl(c)).ToArray());
        if (clean.Length == 0) return;
        var textWidth = g.MeasureString(clean, font).Width;
        if (textWidth <= bounds.Width)
        {
            g.DrawString(clean, font, brush, bounds.Left, bounds.Top);
            return;
        }
        var cycleWidth = textWidth + 28;
        var x = bounds.Left - offset % Math.Max(1, (int)cycleWidth);
        var state = g.Save();
        g.SetClip(bounds);
        g.DrawString(clean, font, brush, x, bounds.Top);
        if (textWidth > bounds.Width) g.DrawString(clean, font, brush, x + cycleWidth, bounds.Top);
        g.Restore(state);
    }

    public void Dispose() => _handle.Dispose();

    private const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
    private const uint GENERIC_WRITE = 0x40000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
    [StructLayout(LayoutKind.Sequential)] private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr detailData, int detailDataSize, out int requiredSize, IntPtr deviceInfoData);
    [DllImport("setupapi.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);
    [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);
}

/// <summary>Direct USB OLED writer for the original Arctis Pro Wireless transmitter (VID 1038, PID 1290).</summary>
internal sealed class ArctisProDisplay : IDisposable
{
    private const ushort VendorId = 0x1038;
    private const ushort ProductId = 0x1290;
    private readonly SafeFileHandle _handle;
    private readonly int _featureReportLength;
    private readonly int _outputReportLength;
    private int _writeFailureStreak;
    private bool _loggedD2OnlyMode;
    private static readonly object HidIoLock = new();
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
    [StructLayout(LayoutKind.Sequential)] private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr detailData, int detailDataSize, out int requiredSize, IntPtr deviceInfoData);
    [DllImport("setupapi.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool WriteFile(SafeFileHandle handle, byte[] buffer, int bytesToWrite, out int bytesWritten, ref OVERLAPPED overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ReadFile(SafeFileHandle handle, byte[] buffer, int bytesToRead, out int bytesRead, ref OVERLAPPED overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateEvent(IntPtr securityAttributes, bool manualReset, bool initialState, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetOverlappedResult(SafeFileHandle handle, ref OVERLAPPED overlapped, out int bytesTransferred, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CancelIoEx(SafeFileHandle handle, ref OVERLAPPED overlapped);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);
    [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);
    [StructLayout(LayoutKind.Sequential)] private struct OVERLAPPED { public IntPtr Internal; public IntPtr InternalHigh; public uint Offset; public uint OffsetHigh; public IntPtr EventHandle; }
    [StructLayout(LayoutKind.Sequential)] private struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
        public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }
    [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);
    [DllImport("hid.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool HidD_SetOutputReport(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);
    private ArctisProDisplay(SafeFileHandle handle, int featureReportLength, int outputReportLength)
    {
        _handle = handle;
        _featureReportLength = featureReportLength;
        _outputReportLength = outputReportLength;
    }

    public static ArctisProDisplay? TryOpen()
    {
        HidD_GetHidGuid(out var hidGuid);
        var set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, 0x2 | 0x10);
        if (set == new IntPtr(-1)) return null;
        try
        {
            var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref iface); index++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out var required, IntPtr.Zero);
                if (required <= 0) continue;
                var detail = Marshal.AllocHGlobal(required);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref iface, detail, required, out _, IntPtr.Zero)) continue;
                    var path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                    if (string.IsNullOrWhiteSpace(path) ||
                        path.IndexOf($"vid_{VendorId:x4}&pid_{ProductId:x4}", StringComparison.OrdinalIgnoreCase) < 0 ||
                        path.IndexOf("mi_00", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    // Match HIDAPI's Windows open mode used by the working Arctis OLED
                    // reference: read/write access and an overlapped HID handle.
                    var handle = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
                    if (handle.IsInvalid) continue;
                    if (!HidD_GetPreparsedData(handle, out var preparsed)) { handle.Dispose(); continue; }
                    int featureReportLength, outputReportLength;
                    try
                    {
                        if (HidP_GetCaps(preparsed, out var caps) != unchecked((int)0x00110000)) { handle.Dispose(); continue; }
                        DockDiagnostics.Write($"Arctis HID candidate MI_00: usagePage=0x{caps.UsagePage:X4}, usage=0x{caps.Usage:X4}, input={caps.InputReportByteLength}, output={caps.OutputReportByteLength}, feature={caps.FeatureReportByteLength}.");
                        featureReportLength = caps.FeatureReportByteLength;
                        outputReportLength = caps.OutputReportByteLength;
                    }
                    finally { HidD_FreePreparsedData(preparsed); }
                    // A D2 report contains its report ID and command followed by the 128x48 bitmap.
                    // D0/D1 screen-ownership commands use the device's short output report.
                    if (featureReportLength < 2 + 128 * 6 || outputReportLength < 4) { handle.Dispose(); continue; }
                    DockDiagnostics.Write($"Opened Arctis transmitter HID interface (feature report={featureReportLength} bytes, output report={outputReportLength} bytes).");
                    return new ArctisProDisplay(handle, featureReportLength, outputReportLength);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return null;
    }

    /// <summary>Reads the original transmitter's headset-on status and its native 0–4 bar battery value.</summary>
    public static (bool HeadsetOffline, int? Bars)? ReadHeadsetBattery()
    {
        HidD_GetHidGuid(out var hidGuid);
        var set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, 0x2 | 0x10);
        if (set == new IntPtr(-1)) return null;
        try
        {
            var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint index = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref iface); index++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out var required, IntPtr.Zero);
                if (required <= 0) continue;
                var detail = Marshal.AllocHGlobal(required);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref iface, detail, required, out _, IntPtr.Zero)) continue;
                    var path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                    if (string.IsNullOrWhiteSpace(path) ||
                        path.IndexOf($"vid_{VendorId:x4}&pid_{ProductId:x4}", StringComparison.OrdinalIgnoreCase) < 0 ||
                        path.IndexOf("mi_00", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    using var handle = CreateFile(path, 0x80000000 | 0x40000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
                    if (handle.IsInvalid) continue;
                    if (!HidD_GetPreparsedData(handle, out var preparsed)) return null;
                    ushort inputLength, outputLength;
                    try
                    {
                        if (HidP_GetCaps(preparsed, out var caps) != unchecked((int)0x00110000)) return null;
                        inputLength = caps.InputReportByteLength;
                        outputLength = caps.OutputReportByteLength;
                    }
                    finally { HidD_FreePreparsedData(preparsed); }
                    if (inputLength < 2 || outputLength < 3) return null;
                    // Serialize battery command/response pairs with OLED frame writes. Concurrent
                    // HID reports to the receiver can interrupt a response or leave partial pixels.
                    lock (HidIoLock)
                    {
                        if (!Request(handle, 0x41, inputLength, outputLength, out var statusPacket)) return null;
                        var responseOffset = statusPacket[0] == 0 && statusPacket.Length > 1 && statusPacket[1] is 0x02 or 0x04 ? 1 : 0;
                        var status = statusPacket[responseOffset];
                        if (status == 0x02) return (true, null);
                        if (status != 0x04) return null;
                        if (!Request(handle, 0x40, inputLength, outputLength, out var batteryPacket)) return (false, null);
                        if (responseOffset >= batteryPacket.Length) return (false, null);
                        var bars = batteryPacket[responseOffset];
                        if (bars > 4) return (false, null);
                        return (false, bars);
                    }
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return null;
    }

    private static bool Request(SafeFileHandle handle, byte command, ushort inputLength, ushort outputLength, out byte[] response)
    {
        response = Array.Empty<byte>();
        // HeadsetControl uses the device's 31-byte legacy packet on interface 0.
        // Windows includes the HID report ID in the report size, so use the
        // descriptor length and leave report ID 0 in byte 0.
        var request = new byte[outputLength];
        request[1] = command;
        request[2] = 0xAA;
        // The Arctis Pro command channel uses HID SET_REPORT (Output) over the
        // control pipe. WriteFile targets the interrupt OUT route when present
        // and is rejected by this transmitter with Win32 31.
        if (!HidD_SetOutputReport(handle, request, request.Length))
        {
            var error = Marshal.GetLastWin32Error();
            DockDiagnostics.Write($"Headset command 0x{command:X2} Output SET_REPORT failed: Win32 {error}: {new System.ComponentModel.Win32Exception(error).Message}.");
            return false;
        }
        response = new byte[inputLength];
        if (!Transfer(handle, response, false, 500, out var received) || received < 1) return false;
        if (received != response.Length) Array.Resize(ref response, received);
        return true;
    }

    private static bool Transfer(SafeFileHandle handle, byte[] buffer, bool write, uint timeoutMs, out int transferred)
    {
        transferred = 0;
        var eventHandle = CreateEvent(IntPtr.Zero, true, false, null);
        if (eventHandle == IntPtr.Zero) return false;
        try
        {
            var overlapped = new OVERLAPPED { EventHandle = eventHandle };
            var completed = write
                ? WriteFile(handle, buffer, buffer.Length, out transferred, ref overlapped)
                : ReadFile(handle, buffer, buffer.Length, out transferred, ref overlapped);
            if (completed) return true;
            if (Marshal.GetLastWin32Error() != 997) return false; // ERROR_IO_PENDING
            if (WaitForSingleObject(eventHandle, timeoutMs) != 0)
            {
                CancelIoEx(handle, ref overlapped);
                WaitForSingleObject(eventHandle, 1000);
                return false;
            }
            return GetOverlappedResult(handle, ref overlapped, out transferred, false);
        }
        finally { CloseHandle(eventHandle); }
    }

    public void Show(ScreenFrame frame, int shiftX, int shiftY, bool blank = false)
    {
        const int width = 128, height = 48;
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Black);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
            if (!blank) ScreenLayoutRenderer.Draw(g, width, height, frame, shiftX, shiftY);
        }

        var packed = new byte[128 * 6];
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[width * 4];
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                for (var x = 0; x < width; x++)
                    if (row[x * 4 + 2] > 80)
                        packed[(y / 8) * width + x] |= (byte)(1 << (y & 7));
            }
        }
        finally { bitmap.UnlockBits(data); }

        var report = new byte[_featureReportLength];
        report[0] = 0;
        report[1] = 0xD2;
        Buffer.BlockCopy(packed, 0, report, 2, packed.Length);
        // Battery polling runs on a worker thread. Skip this animation frame if its request
        // currently owns the headset HID link, rather than interleaving protocol packets.
        if (!System.Threading.Monitor.TryEnter(HidIoLock)) return;
        try
        {
            // Send the D2 image Feature Report directly. A known Windows
            // reference for this VID/PID uses D2 without the D0/D1 preamble,
            // and the preamble is returning Win32 31 on this transmitter.
            if (!HidD_SetFeature(_handle, report, report.Length))
            {
                var error = Marshal.GetLastWin32Error();
                var failure = new System.ComponentModel.Win32Exception(error,
                    $"The Arctis Pro transmitter rejected its OLED update (report {_featureReportLength} bytes; Win32 {error}: {new System.ComponentModel.Win32Exception(error).Message}).");
                _writeFailureStreak++;
                DockDiagnostics.Write($"D2 OLED feature write failed (streak={_writeFailureStreak}, report={report.Length} bytes): {failure}");
                throw failure;
            }
            if (_writeFailureStreak > 0)
            {
                DockDiagnostics.Write($"D2 OLED feature write recovered after {_writeFailureStreak} consecutive failure(s).");
                _writeFailureStreak = 0;
            }
            if (!_loggedD2OnlyMode)
            {
                DockDiagnostics.Write("D2-only mode succeeded; the transmitter accepted an OLED frame without D0/D1 commands.");
                _loggedD2OnlyMode = true;
            }
        }
        finally { System.Threading.Monitor.Exit(HidIoLock); }
    }

    internal static void DrawBatteryIcon(Graphics g, Brush brush, int bars, int shiftX, int shiftY, int iconWidth, int iconHeight, int iconTop, int iconLeft = 3)
    {
        using var icon = new Bitmap(32, 13);
        using (var iconGraphics = Graphics.FromImage(icon))
        {
            iconGraphics.Clear(Color.Black);
            DrawBatteryIconAtNativeSize(iconGraphics, Brushes.White, bars);
        }

        var interpolation = g.InterpolationMode;
        var pixelOffset = g.PixelOffsetMode;
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        g.DrawImage(icon, new Rectangle(iconLeft + shiftX, iconTop + shiftY, iconWidth, iconHeight),
            new Rectangle(0, 0, icon.Width, icon.Height), GraphicsUnit.Pixel);
        g.InterpolationMode = interpolation;
        g.PixelOffsetMode = pixelOffset;
    }

    private static void DrawBatteryIconAtNativeSize(Graphics g, Brush brush, int bars)
    {
        const int x = 0, y = 0;
        using var pen = new Pen(Color.White, 1);
        // Pixel mask traced from the user's icon, followed by its four-cell battery.
        string[] headset =
        [
            "..........",
            ".########.",
            "##########",
            "##......##",
            "##......##",
            "##......##",
            "##......##",
            "###....###",
            "####..####",
            "####..####",
            "####..####",
            "####..####"
        ];
        for (var row = 0; row < headset.Length; row++)
            for (var column = 0; column < headset[row].Length; column++)
                if (headset[row][column] == '#')
                    g.FillRectangle(brush, x + column, y + row, 1, 1);

        g.DrawRectangle(pen, x + 13, y + 1, 16, 11);
        g.FillRectangle(brush, x + 30, y + 5, 2, 3);
        for (var i = 0; i < 4; i++)
        {
            if (i < bars)
                g.FillRectangle(brush, x + 14 + i * 4, y + 2, 3, 10);
        }
    }

    private static void DrawScrollingLine(Graphics g, string value, Font font, Brush brush, RectangleF bounds, long offset)
    {
        var clean = new string((value ?? "").Where(c => !char.IsControl(c)).ToArray());
        if (clean.Length == 0) return;
        var textWidth = g.MeasureString(clean, font).Width;
        if (textWidth <= bounds.Width)
        {
            g.DrawString(clean, font, brush, bounds.Left, bounds.Top);
            return;
        }
        var cycleWidth = textWidth + 28;
        var x = bounds.Left - offset % Math.Max(1, (int)cycleWidth);
        var state = g.Save();
        g.SetClip(bounds);
        g.DrawString(clean, font, brush, x, bounds.Top);
        if (textWidth > bounds.Width) g.DrawString(clean, font, brush, x + cycleWidth, bounds.Top);
        g.Restore(state);
    }

    public void Dispose() => _handle.Dispose();
}
