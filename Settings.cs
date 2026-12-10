using System.Drawing;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace SteelOLED;

internal sealed class CompanionSettings
{
    public int SongScrollSpeedPixelsPerSecond { get; set; } = 12;
    public int NotificationScrollSpeedPixelsPerSecond { get; set; } = 12;
    public int IdleBlankMinutes { get; set; } = 10;
    public int MusicStopIdleSeconds { get; set; } = 5;
    public int NotificationMinimumSeconds { get; set; } = 8;
    public int DockNotificationMinimumSeconds { get; set; } = 4;
    public int BatteryIconWidth { get; set; } = 24;
    public int BatteryIconHeight { get; set; } = 11;
    public int BatteryIconTop { get; set; } = 9;
    public bool HideDockBatteryDuringMusic { get; set; } = true;
    public bool HideDockBatteryDuringNotifications { get; set; } = true;
    public bool ShowKeyboardBatteryDuringMusic { get; set; } = true;
    public int KeyboardBatteryWidth { get; set; } = 18;
    public int KeyboardBatteryHeight { get; set; } = 8;
    public int KeyboardBatteryLeft { get; set; } = 107;
    public int KeyboardBatteryTop { get; set; } = 2;
    public bool ShowNotificationsOnKeyboard { get; set; } = true;
    public bool ShowNotificationsOnDock { get; set; } = true;
    public bool ShowNowPlayingOnDock { get; set; } = true;
    public bool DarkMode { get; set; } = true;
    public string AccentTheme { get; set; } = "Steel Teal";
    public int SkipHotkeyKeyCode { get; set; } = (int)Keys.N;
    public int SkipHotkeyModifiers { get; set; } = 3;
    public List<string> IgnoredApps { get; set; } = new();
    public List<ScreenLayoutElement> ScreenElements { get; set; } = ScreenLayoutDefaults.Create();
}

internal static class SettingsStore
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SteelOLED", "settings.json");

    public static CompanionSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new CompanionSettings();
            var json = File.ReadAllText(FilePath);
            var hasSavedScreenLayout = json.IndexOf("\"ScreenElements\"", StringComparison.OrdinalIgnoreCase) >= 0;
            var settings = new JavaScriptSerializer().Deserialize<CompanionSettings>(json);
            if (settings is null) return new CompanionSettings();
            settings.SongScrollSpeedPixelsPerSecond = Math.Min(40, Math.Max(1, settings.SongScrollSpeedPixelsPerSecond));
            settings.NotificationScrollSpeedPixelsPerSecond = Math.Min(40, Math.Max(1, settings.NotificationScrollSpeedPixelsPerSecond));
            settings.IdleBlankMinutes = Math.Min(60, Math.Max(0, settings.IdleBlankMinutes));
            settings.MusicStopIdleSeconds = Math.Min(60, Math.Max(0, settings.MusicStopIdleSeconds));
            settings.NotificationMinimumSeconds = Math.Min(60, Math.Max(3, settings.NotificationMinimumSeconds));
            settings.DockNotificationMinimumSeconds = Math.Min(30, Math.Max(2, settings.DockNotificationMinimumSeconds));
            settings.BatteryIconWidth = Math.Min(48, Math.Max(8, settings.BatteryIconWidth));
            settings.BatteryIconHeight = Math.Min(24, Math.Max(4, settings.BatteryIconHeight));
            settings.BatteryIconTop = Math.Min(48 - settings.BatteryIconHeight, Math.Max(0, settings.BatteryIconTop));
            settings.KeyboardBatteryWidth = Math.Min(48, Math.Max(8, settings.KeyboardBatteryWidth));
            settings.KeyboardBatteryHeight = Math.Min(24, Math.Max(4, settings.KeyboardBatteryHeight));
            settings.KeyboardBatteryLeft = Math.Min(128 - settings.KeyboardBatteryWidth, Math.Max(0, settings.KeyboardBatteryLeft));
            settings.KeyboardBatteryTop = Math.Min(40 - settings.KeyboardBatteryHeight, Math.Max(0, settings.KeyboardBatteryTop));
            if (settings.SkipHotkeyKeyCode is <= 0 or >= 256) settings.SkipHotkeyKeyCode = (int)Keys.N;
            settings.SkipHotkeyModifiers &= 0x0F;
            if (settings.SkipHotkeyModifiers == 0) settings.SkipHotkeyModifiers = 3;
            settings.IgnoredApps ??= new List<string>();
            if (string.IsNullOrWhiteSpace(settings.AccentTheme)) settings.AccentTheme = "Steel Teal";
            settings.ScreenElements ??= ScreenLayoutDefaults.Create();
            if (!hasSavedScreenLayout)
            {
                ApplyLegacyBatteryLayout(settings, "Dock", settings.BatteryIconWidth, settings.BatteryIconHeight, 3, settings.BatteryIconTop);
                ApplyLegacyBatteryLayout(settings, "Keyboard", settings.KeyboardBatteryWidth, settings.KeyboardBatteryHeight, settings.KeyboardBatteryLeft, settings.KeyboardBatteryTop);
            }
            return settings;
        }
        catch { return new CompanionSettings(); }
    }

    private static void ApplyLegacyBatteryLayout(CompanionSettings settings, string device, int width, int height, int x, int y)
    {
        var defaultScene = device == "Dock" ? "Idle" : "Music";
        foreach (var item in settings.ScreenElements.Where(item => item.Device == device && item.Scene == defaultScene && item.Id == "Battery"))
        {
            item.Width = width;
            item.Height = height;
            item.X = x;
            item.Y = y;
        }
    }

    public static void Save(CompanionSettings settings)
    {
        var folder = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(folder);
        var json = new JavaScriptSerializer().Serialize(settings);
        File.WriteAllText(FilePath, PrettyPrintJson(json));
    }

    private static string PrettyPrintJson(string json)
    {
        var output = new System.Text.StringBuilder();
        var indent = 0;
        var inString = false;
        var escaped = false;
        foreach (var ch in json)
        {
            if (inString)
            {
                output.Append(ch);
                if (escaped) escaped = false;
                else if (ch == '\\') escaped = true;
                else if (ch == '"') inString = false;
                continue;
            }
            if (ch == '"') { inString = true; output.Append(ch); }
            else if (ch is '{' or '[')
            {
                output.Append(ch).AppendLine();
                indent++;
                output.Append(' ', indent * 2);
            }
            else if (ch is '}' or ']')
            {
                output.AppendLine();
                indent--;
                output.Append(' ', Math.Max(0, indent * 2)).Append(ch);
            }
            else if (ch == ',') output.Append(ch).AppendLine().Append(' ', indent * 2);
            else if (ch == ':') output.Append(": ");
            else if (!char.IsWhiteSpace(ch)) output.Append(ch);
        }
        return output.ToString() + Environment.NewLine;
    }
}

internal sealed class SettingsDialog : Form
{
    private readonly CompanionSettings _settings;
    private readonly NumericUpDown _songSpeed = new();
    private readonly NumericUpDown _notificationSpeed = new();
    private readonly NumericUpDown _idleBlankMinutes = new();
    private readonly NumericUpDown _musicStopIdleSeconds = new();
    private readonly NumericUpDown _notificationMinimumSeconds = new();
    private readonly NumericUpDown _dockNotificationMinimumSeconds = new();
    private readonly NumericUpDown _batteryIconWidth = new();
    private readonly NumericUpDown _batteryIconHeight = new();
    private readonly NumericUpDown _batteryIconTop = new();
    private readonly NumericUpDown _keyboardBatteryWidth = new();
    private readonly NumericUpDown _keyboardBatteryHeight = new();
    private readonly NumericUpDown _keyboardBatteryLeft = new();
    private readonly NumericUpDown _keyboardBatteryTop = new();
    private readonly CheckBox _darkMode = new();
    private readonly CheckBox _showNotificationsOnKeyboard = new();
    private readonly CheckBox _showNotificationsOnDock = new();
    private readonly CheckBox _showNowPlayingOnDock = new();
    private readonly CheckBox _hideDockBatteryDuringMusic = new();
    private readonly CheckBox _hideDockBatteryDuringNotifications = new();
    private readonly CheckBox _showKeyboardBatteryDuringMusic = new();
    private readonly TextBox _skipHotkey = new();
    private int _hotkeyKeyCode;
    private int _hotkeyModifiers;
    private readonly ComboBox _appName = new();
    private readonly ComboBox _accentTheme = new();
    private readonly ListBox _ignored = new();
    public event EventHandler? Saved;
    public event EventHandler? CancelRequested;

    public SettingsDialog(CompanionSettings settings, IEnumerable<string> appSuggestions)
    {
        _settings = settings;
        Text = "Steel OLED Settings";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(970, 650);
        Font = new Font("Segoe UI", 10f, FontStyle.Regular);

        var songSpeedLabel = new Label { Text = "Song title / artist speed (px/sec)", AutoSize = true, Location = new Point(18, 18) };
        ConfigureSpeed(_songSpeed, settings.SongScrollSpeedPixelsPerSecond, 18, 42);
        var notificationSpeedLabel = new Label { Text = "Notification speed (px/sec)", AutoSize = true, Location = new Point(230, 18) };
        ConfigureSpeed(_notificationSpeed, settings.NotificationScrollSpeedPixelsPerSecond, 230, 42);
        var speedHint = new Label { Text = "Long text scrolls at its selected speed. Short text stays still.", AutoSize = true, ForeColor = Color.DimGray, Location = new Point(18, 76) };

        var protectionLabel = new Label { Text = "OLED protection", AutoSize = true, Location = new Point(18, 102) };
        _idleBlankMinutes.SetBounds(18, 126, 90, 28);
        _idleBlankMinutes.Minimum = 0;
        _idleBlankMinutes.Maximum = 60;
        _idleBlankMinutes.Value = Math.Min(60, Math.Max(0, settings.IdleBlankMinutes));
        var blankHint = new Label { Text = "Blank screens when idle (0 = never)", AutoSize = true, ForeColor = Color.DimGray, Location = new Point(118, 132) };
        _darkMode.Text = "Dark app theme";
        _darkMode.Checked = settings.DarkMode;
        _darkMode.SetBounds(286, 126, 136, 28);

        var hotkeyLabel = new Label { Text = "Skip notification shortcut", AutoSize = true, Location = new Point(18, 160) };
        _hotkeyKeyCode = settings.SkipHotkeyKeyCode is > 0 and < 256 ? settings.SkipHotkeyKeyCode : (int)Keys.N;
        _hotkeyModifiers = settings.SkipHotkeyModifiers & 0x0F;
        _skipHotkey.ReadOnly = true;
        _skipHotkey.SetBounds(18, 184, 180, 28);
        UpdateHotkeyText();
        _skipHotkey.KeyDown += CaptureHotkey;
        var hotkeyHint = new Label { Text = "Click here, then press a key with Ctrl, Alt, or Shift.", AutoSize = true, ForeColor = Color.DimGray, Location = new Point(208, 190) };

        var behaviorLabel = new Label { Text = "Display behavior", AutoSize = true, Location = new Point(18, 224) };
        _showNotificationsOnKeyboard.Text = "Show notifications on keyboard";
        _showNotificationsOnKeyboard.Checked = settings.ShowNotificationsOnKeyboard;
        _showNotificationsOnKeyboard.SetBounds(18, 248, 195, 24);
        _showNotificationsOnDock.Text = "Show sender / app on dock";
        _showNotificationsOnDock.Checked = settings.ShowNotificationsOnDock;
        _showNotificationsOnDock.SetBounds(220, 248, 202, 24);
        _showNowPlayingOnDock.Text = "Show now playing on dock";
        _showNowPlayingOnDock.Checked = settings.ShowNowPlayingOnDock;
        _showNowPlayingOnDock.SetBounds(18, 274, 220, 24);

        ConfigureSeconds(_musicStopIdleSeconds, settings.MusicStopIdleSeconds, 18, 309, 0, 60);
        var musicStopHint = new Label { Text = "Return dock to idle after music stops (seconds)", AutoSize = true, Location = new Point(96, 314) };
        ConfigureSeconds(_notificationMinimumSeconds, settings.NotificationMinimumSeconds, 18, 344, 3, 60);
        var notificationMinimumHint = new Label { Text = "Minimum scrolling keyboard alert time (seconds)", AutoSize = true, Location = new Point(96, 349) };
        ConfigureSeconds(_dockNotificationMinimumSeconds, settings.DockNotificationMinimumSeconds, 18, 379, 2, 30);
        var dockNotificationMinimumHint = new Label { Text = "Minimum scrolling dock alert time (seconds)", AutoSize = true, Location = new Point(96, 384) };

        var appLabel = new Label { Text = "Ignore notifications from these apps", AutoSize = true, Location = new Point(18, 418) };
        _appName.SetBounds(18, 444, 500, 28);
        _appName.DropDownStyle = ComboBoxStyle.DropDown;
        _appName.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        _appName.AutoCompleteSource = AutoCompleteSource.CustomSource;
        var suggestions = new AutoCompleteStringCollection();
        foreach (var name in appSuggestions.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name))
            suggestions.Add(name);
        _appName.AutoCompleteCustomSource = suggestions;
        _appName.Items.AddRange(suggestions.Cast<object>().ToArray());
        _appName.Text = "Snipping Tool";
        var add = new Button { Text = "Add app", Bounds = new Rectangle(530, 443, 120, 30), Tag = "primary" };
        _ignored.SetBounds(18, 482, 500, 104);
        foreach (var app in settings.IgnoredApps) _ignored.Items.Add(app);
        var remove = new Button { Text = "Remove selected", Bounds = new Rectangle(530, 482, 135, 38) };
        var filterHint = new Label
        {
            Text = "Type part of an app name, choose a suggestion, then Add. Matching is case-insensitive.",
            AutoSize = false,
            Bounds = new Rectangle(18, 590, 485, 34),
            ForeColor = Color.DimGray
        };
        var batteryGroup = new Panel { Bounds = new Rectangle(18, 632, 404, 104), Tag = "card" };
        batteryGroup.Controls.Add(new Label { Text = "Dock battery icon", Font = new Font("Segoe UI", 10, FontStyle.Bold), AutoSize = true, Location = new Point(12, 10) });
        var batteryWidthLabel = new Label { Text = "W", AutoSize = true, Location = new Point(12, 37) };
        ConfigureBatteryValue(_batteryIconWidth, settings.BatteryIconWidth, 32, 31, 8, 48, 50);
        var batteryHeightLabel = new Label { Text = "H", AutoSize = true, Location = new Point(94, 37) };
        ConfigureBatteryValue(_batteryIconHeight, settings.BatteryIconHeight, 112, 31, 4, 24, 50);
        var batteryTopLabel = new Label { Text = "Y", AutoSize = true, Location = new Point(174, 37) };
        ConfigureBatteryValue(_batteryIconTop, settings.BatteryIconTop, 192, 31, 0, 44, 50);
        _hideDockBatteryDuringMusic.Text = "Hide on dock during music";
        _hideDockBatteryDuringMusic.Checked = settings.HideDockBatteryDuringMusic;
        _hideDockBatteryDuringMusic.SetBounds(12, 69, 175, 24);
        _hideDockBatteryDuringNotifications.Text = "Hide on dock during alerts";
        _hideDockBatteryDuringNotifications.Checked = settings.HideDockBatteryDuringNotifications;
        _hideDockBatteryDuringNotifications.SetBounds(196, 69, 195, 24);
        batteryGroup.Controls.AddRange([batteryWidthLabel, _batteryIconWidth, batteryHeightLabel, _batteryIconHeight, batteryTopLabel, _batteryIconTop, _hideDockBatteryDuringMusic, _hideDockBatteryDuringNotifications]);
        _batteryIconHeight.ValueChanged += (_, _) => _batteryIconTop.Maximum = 48 - _batteryIconHeight.Value;
        var keyboardBatteryGroup = new Panel { Bounds = new Rectangle(18, 744, 404, 104), Tag = "card" };
        keyboardBatteryGroup.Controls.Add(new Label { Text = "Keyboard battery icon during music", Font = new Font("Segoe UI", 10, FontStyle.Bold), AutoSize = true, Location = new Point(12, 10) });
        _showKeyboardBatteryDuringMusic.Text = "Show headset battery while music is playing";
        _showKeyboardBatteryDuringMusic.Checked = settings.ShowKeyboardBatteryDuringMusic;
        _showKeyboardBatteryDuringMusic.SetBounds(12, 34, 320, 24);
        var keyboardWidthLabel = new Label { Text = "W", AutoSize = true, Location = new Point(12, 63) };
        ConfigureBatteryValue(_keyboardBatteryWidth, settings.KeyboardBatteryWidth, 32, 57, 8, 48, 50);
        var keyboardHeightLabel = new Label { Text = "H", AutoSize = true, Location = new Point(96, 63) };
        ConfigureBatteryValue(_keyboardBatteryHeight, settings.KeyboardBatteryHeight, 114, 57, 4, 24, 50);
        var keyboardLeftLabel = new Label { Text = "X", AutoSize = true, Location = new Point(185, 63) };
        ConfigureBatteryValue(_keyboardBatteryLeft, settings.KeyboardBatteryLeft, 203, 57, 0, 120, 50);
        var keyboardTopLabel = new Label { Text = "Y", AutoSize = true, Location = new Point(274, 63) };
        ConfigureBatteryValue(_keyboardBatteryTop, settings.KeyboardBatteryTop, 292, 57, 0, 36, 50);
        keyboardBatteryGroup.Controls.AddRange([_showKeyboardBatteryDuringMusic, keyboardWidthLabel, _keyboardBatteryWidth, keyboardHeightLabel, _keyboardBatteryHeight, keyboardLeftLabel, _keyboardBatteryLeft, keyboardTopLabel, _keyboardBatteryTop]);
        _keyboardBatteryWidth.ValueChanged += (_, _) => _keyboardBatteryLeft.Maximum = 128 - _keyboardBatteryWidth.Value;
        _keyboardBatteryHeight.ValueChanged += (_, _) => _keyboardBatteryTop.Maximum = 40 - _keyboardBatteryHeight.Value;
        var pathHint = new Label { Text = SettingsStore.FilePath, AutoEllipsis = true, Bounds = new Rectangle(18, 852, 404, 20), ForeColor = Color.DimGray };
        _accentTheme.DropDownStyle = ComboBoxStyle.DropDownList;
        _accentTheme.Items.AddRange(["Steel Teal", "Arctic Blue", "Violet", "Ember", "Rose"]);
        _accentTheme.SelectedItem = _accentTheme.Items.Contains(settings.AccentTheme) ? settings.AccentTheme : "Steel Teal";
        var themeCaption = new Label { Text = "Accent color", AutoSize = true, Location = new Point(20, 74) };
        _accentTheme.SetBounds(20, 98, 230, 32);
        var themeHint = new Label { Text = "Changes the highlight color across the app.", AutoSize = true, ForeColor = Color.DimGray, Location = new Point(20, 140) };
        var save = new Button { Text = "Save settings", Bounds = new Rectangle(780, 604, 112, 32), Tag = "primary" };
        var cancel = new Button { Text = "Back", Bounds = new Rectangle(900, 604, 58, 32) };

        var nav = new Panel { Bounds = new Rectangle(0, 0, 155, 650), BackColor = Color.FromArgb(16, 18, 22), Tag = "rail" };
        nav.Controls.Add(new Label { Text = "SETTINGS", Font = new Font("Segoe UI", 9, FontStyle.Bold), ForeColor = Color.Gray, AutoSize = true, Location = new Point(18, 22) });
        var pageTitle = new Label { Text = "Playback", Font = new Font("Segoe UI", 20, FontStyle.Bold), AutoSize = true, Location = new Point(178, 14) };
        var pages = new Dictionary<string, Panel>();
        foreach (var name in new[] { "Playback", "Notifications", "OLED & battery", "Appearance" })
        {
            var page = new Panel { Bounds = new Rectangle(175, 58, 770, 550), BackColor = Color.Transparent, Visible = name == "Playback", Tag = "canvas" };
            page.Tag = "settingsPage";
            pages[name] = page;
            Controls.Add(page);
            var button = new Button { Text = name, Bounds = new Rectangle(12, 62 + pages.Count * 48, 132, 40), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 0, 0), Tag = name == "Playback" ? "nav" : "railButton" };
            button.Click += (_, _) =>
            {
                foreach (var pair in pages) pair.Value.Visible = pair.Key == name;
                pageTitle.Text = name;
                foreach (Control item in nav.Controls.OfType<Button>()) item.Tag = item.Text == name ? "nav" : "railButton";
                ApplySettingsStyle(this, _settings.DarkMode, _settings.AccentTheme);
            };
            nav.Controls.Add(button);
        }
        var playbackCard = SettingsCard("Tune scrolling and when playback returns to idle");
        var notificationsCard = SettingsCard("Choose what appears and how alerts behave");
        var oledCard = SettingsCard("Protect and position your OLED elements");
        var appearanceCard = SettingsCard("Set the app's look and feel");
        pages["Playback"].Controls.Add(playbackCard);
        pages["Notifications"].Controls.Add(notificationsCard);
        pages["OLED & battery"].Controls.Add(oledCard);
        pages["Appearance"].Controls.Add(appearanceCard);
        Place(playbackCard, songSpeedLabel, 20, 58); Place(playbackCard, _songSpeed, 20, 82); Place(playbackCard, speedHint, 20, 122);
        Place(playbackCard, _musicStopIdleSeconds, 20, 180); Place(playbackCard, musicStopHint, 105, 185);
        Place(notificationsCard, notificationSpeedLabel, 20, 48); Place(notificationsCard, _notificationSpeed, 20, 72);
        Place(notificationsCard, _showNotificationsOnKeyboard, 20, 120); Place(notificationsCard, _showNotificationsOnDock, 260, 120); Place(notificationsCard, _showNowPlayingOnDock, 20, 150);
        Place(notificationsCard, _notificationMinimumSeconds, 20, 194); Place(notificationsCard, notificationMinimumHint, 105, 199);
        Place(notificationsCard, _dockNotificationMinimumSeconds, 20, 229); Place(notificationsCard, dockNotificationMinimumHint, 105, 234);
        Place(notificationsCard, appLabel, 20, 277); Place(notificationsCard, _appName, 20, 302); Place(notificationsCard, add, 530, 301);
        Place(notificationsCard, _ignored, 20, 340); Place(notificationsCard, remove, 530, 340); Place(notificationsCard, filterHint, 20, 452);
        Place(notificationsCard, hotkeyLabel, 20, 503); Place(notificationsCard, _skipHotkey, 20, 520); Place(notificationsCard, hotkeyHint, 210, 526);
        Place(oledCard, protectionLabel, 20, 48); Place(oledCard, _idleBlankMinutes, 20, 72); Place(oledCard, blankHint, 120, 78);
        batteryGroup.SetBounds(20, 128, 710, 104); Place(oledCard, batteryGroup, 20, 128);
        keyboardBatteryGroup.SetBounds(20, 258, 710, 104); Place(oledCard, keyboardBatteryGroup, 20, 258); Place(oledCard, pathHint, 20, 384);
        Place(appearanceCard, _darkMode, 20, 48); Place(appearanceCard, themeCaption, 20, 88); Place(appearanceCard, _accentTheme, 20, 112); Place(appearanceCard, themeHint, 20, 154);
        Controls.Add(nav); Controls.Add(pageTitle); Controls.Add(save); Controls.Add(cancel);
        void Place(Control destination, Control item, int x, int y) { item.Location = new Point(x, y); destination.Controls.Add(item); }
        AcceptButton = save;
        CancelButton = cancel;
        add.Click += (_, _) => AddFilter();
        _appName.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { AddFilter(); e.SuppressKeyPress = true; } };
        remove.Click += (_, _) => { if (_ignored.SelectedIndex >= 0) _ignored.Items.RemoveAt(_ignored.SelectedIndex); };
        save.Click += (_, _) => SaveSettings();
        cancel.Click += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);
        _darkMode.CheckedChanged += (_, _) => { UiTheme.Apply(this, _darkMode.Checked); ApplySettingsStyle(this, _darkMode.Checked, _settings.AccentTheme); };
        UiTheme.Apply(this, settings.DarkMode);
        foreach (var button in nav.Controls.OfType<Button>())
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.UseVisualStyleBackColor = false;
        }
        ApplySettingsStyle(this, settings.DarkMode, settings.AccentTheme);
    }

    private static Panel SettingsCard(string heading)
    {
        var panel = new Panel { Bounds = new Rectangle(0, 0, 750, 570), BackColor = Color.FromArgb(31, 35, 44), BorderStyle = BorderStyle.None, Padding = new Padding(2), Tag = "card" };
        panel.Controls.Add(new Label { Text = heading, Font = new Font("Segoe UI", 11, FontStyle.Bold), ForeColor = Color.FromArgb(150, 161, 175), AutoSize = true, Location = new Point(20, 14) });
        RoundedCorners.Apply(panel, 14);
        return panel;
    }

    private static void ApplySettingsStyle(Control root, bool dark, string theme)
    {
        var accent = theme switch
        {
            "Arctic Blue" => Color.FromArgb(73, 164, 235),
            "Violet" => Color.FromArgb(165, 116, 255),
            "Ember" => Color.FromArgb(255, 143, 77),
            "Rose" => Color.FromArgb(242, 102, 150),
            _ => Color.FromArgb(72, 205, 177)
        };
        foreach (Control control in root.Controls)
        {
            if (control is Panel panel)
                panel.BackColor = panel.Width < 200
                    ? (dark ? Color.FromArgb(15, 18, 24) : Color.FromArgb(232, 235, 239))
                    : (dark ? Color.FromArgb(31, 35, 44) : Color.White);
            if (control is Button button)
            {
                var active = button.Tag as string == "nav";
                var primary = button.Tag as string == "primary";
                button.FlatStyle = FlatStyle.Flat;
                button.UseVisualStyleBackColor = false;
                button.FlatAppearance.BorderSize = 0;
                button.BackColor = primary ? Color.FromArgb(accent.R * 2 / 3, accent.G * 2 / 3, accent.B * 2 / 3)
                    : active ? (dark ? Color.FromArgb(accent.R / 4, accent.G / 4, accent.B / 4) : Color.FromArgb(222, 237, 234))
                    : (dark ? Color.FromArgb(15, 18, 24) : Color.FromArgb(232, 235, 239));
                button.ForeColor = (active || primary) ? Color.White : (dark ? Color.FromArgb(220, 225, 233) : Color.FromArgb(45, 52, 59));
                RoundedCorners.Apply(button, 9);
            }
            if (control is Panel card && card.Tag as string == "card") RoundedCorners.Apply(card, 14);
            if (control is TextBox textBox)
            {
                textBox.BackColor = dark ? Color.FromArgb(21, 24, 30) : Color.FromArgb(248, 249, 251);
                textBox.ForeColor = dark ? Color.FromArgb(238, 241, 246) : Color.FromArgb(35, 42, 48);
                textBox.BorderStyle = BorderStyle.FixedSingle;
            }
            if (control is ComboBox combo)
            {
                combo.BackColor = dark ? Color.FromArgb(21, 24, 30) : Color.White;
                combo.ForeColor = dark ? Color.FromArgb(238, 241, 246) : Color.FromArgb(35, 42, 48);
            }
            if (control is GroupBox group)
            {
                group.ForeColor = dark ? Color.FromArgb(225, 230, 239) : Color.FromArgb(45, 52, 59);
                group.BackColor = dark ? Color.FromArgb(31, 35, 44) : Color.White;
            }
            if (control is Label label && label.ForeColor == Color.DimGray)
                label.ForeColor = dark ? Color.FromArgb(157, 166, 180) : Color.FromArgb(98, 108, 119);
            ApplySettingsStyle(control, dark, theme);
        }
    }

    private static void ConfigureSpeed(NumericUpDown control, int value, int x, int y)
    {
        control.SetBounds(x, y, 100, 28);
        control.Minimum = 1;
        control.Maximum = 40;
        control.Value = Math.Min(40, Math.Max(1, value));
    }

    private static void ConfigureSeconds(NumericUpDown control, int value, int x, int y, int min, int max)
    {
        control.SetBounds(x, y, 68, 27);
        control.Minimum = min;
        control.Maximum = max;
        control.Value = Math.Min(max, Math.Max(min, value));
    }

    private static void ConfigureBatteryValue(NumericUpDown control, int value, int x, int y, int min, int max, int width = 62)
    {
        control.SetBounds(x, y, width, 27);
        control.Minimum = min;
        control.Maximum = max;
        control.Value = Math.Min(max, Math.Max(min, value));
    }

    private void CaptureHotkey(object? sender, KeyEventArgs e)
    {
        var key = (int)(e.KeyCode & Keys.KeyCode);
        if (key is 0 or (int)Keys.ControlKey or (int)Keys.ShiftKey or (int)Keys.Menu or (int)Keys.LWin or (int)Keys.RWin) return;
        var modifiers = 0;
        if (e.Control) modifiers |= 0x02;
        if (e.Alt) modifiers |= 0x01;
        if (e.Shift) modifiers |= 0x04;
        if (modifiers == 0)
        {
            MessageBox.Show(this, "Choose a shortcut that includes Ctrl, Alt, or Shift.", "Skip notification shortcut", MessageBoxButtons.OK, MessageBoxIcon.Information);
            e.SuppressKeyPress = true;
            return;
        }
        _hotkeyKeyCode = key;
        _hotkeyModifiers = modifiers;
        UpdateHotkeyText();
        e.SuppressKeyPress = true;
    }

    private void UpdateHotkeyText()
    {
        var prefix = string.Join("+", new[]
        {
            (_hotkeyModifiers & 0x02) != 0 ? "Ctrl" : null,
            (_hotkeyModifiers & 0x01) != 0 ? "Alt" : null,
            (_hotkeyModifiers & 0x04) != 0 ? "Shift" : null,
            (_hotkeyModifiers & 0x08) != 0 ? "Win" : null
        }.Where(part => part is not null));
        _skipHotkey.Text = prefix + "+" + ((Keys)_hotkeyKeyCode).ToString();
    }

    private void AddFilter()
    {
        var name = _appName.Text.Trim();
        if (name.Length == 0) return;
        if (!_ignored.Items.Cast<string>().Any(value => value.Equals(name, StringComparison.OrdinalIgnoreCase)))
            _ignored.Items.Add(name);
        _appName.SelectAll();
        _appName.Focus();
    }

    private void SaveSettings()
    {
        _settings.SongScrollSpeedPixelsPerSecond = (int)_songSpeed.Value;
        _settings.NotificationScrollSpeedPixelsPerSecond = (int)_notificationSpeed.Value;
        _settings.IdleBlankMinutes = (int)_idleBlankMinutes.Value;
        _settings.MusicStopIdleSeconds = (int)_musicStopIdleSeconds.Value;
        _settings.NotificationMinimumSeconds = (int)_notificationMinimumSeconds.Value;
        _settings.DockNotificationMinimumSeconds = (int)_dockNotificationMinimumSeconds.Value;
        _settings.BatteryIconWidth = (int)_batteryIconWidth.Value;
        _settings.BatteryIconHeight = (int)_batteryIconHeight.Value;
        _settings.BatteryIconTop = (int)_batteryIconTop.Value;
        _settings.HideDockBatteryDuringMusic = _hideDockBatteryDuringMusic.Checked;
        _settings.HideDockBatteryDuringNotifications = _hideDockBatteryDuringNotifications.Checked;
        _settings.ShowKeyboardBatteryDuringMusic = _showKeyboardBatteryDuringMusic.Checked;
        _settings.KeyboardBatteryWidth = (int)_keyboardBatteryWidth.Value;
        _settings.KeyboardBatteryHeight = (int)_keyboardBatteryHeight.Value;
        _settings.KeyboardBatteryLeft = (int)_keyboardBatteryLeft.Value;
        _settings.KeyboardBatteryTop = (int)_keyboardBatteryTop.Value;
        ApplyBatteryControlsToLayouts();
        _settings.ShowNotificationsOnKeyboard = _showNotificationsOnKeyboard.Checked;
        _settings.ShowNotificationsOnDock = _showNotificationsOnDock.Checked;
        _settings.ShowNowPlayingOnDock = _showNowPlayingOnDock.Checked;
        _settings.DarkMode = _darkMode.Checked;
        _settings.AccentTheme = _accentTheme.SelectedItem?.ToString() ?? "Steel Teal";
        _settings.SkipHotkeyKeyCode = _hotkeyKeyCode;
        _settings.SkipHotkeyModifiers = _hotkeyModifiers;
        _settings.IgnoredApps = _ignored.Items.Cast<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        try { SettingsStore.Save(_settings); Saved?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not save settings: " + ex.Message, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Error);
            DialogResult = DialogResult.None;
        }
    }

    private void ApplyBatteryControlsToLayouts()
    {
        foreach (var item in _settings.ScreenElements.Where(item => item.Id == "Battery"))
        {
            if (item.Device == "Dock" && item.Scene == "Idle")
            {
                item.Width = (int)_batteryIconWidth.Value;
                item.Height = (int)_batteryIconHeight.Value;
                item.Y = (int)_batteryIconTop.Value;
            }
            else if (item.Device == "Keyboard" && item.Scene == "Music")
            {
                item.Width = (int)_keyboardBatteryWidth.Value;
                item.Height = (int)_keyboardBatteryHeight.Value;
                item.X = (int)_keyboardBatteryLeft.Value;
                item.Y = (int)_keyboardBatteryTop.Value;
            }
        }
    }

    private void SyncBatteryControlsFromLayouts()
    {
        var dock = _settings.ScreenElements.FirstOrDefault(item => item.Device == "Dock" && item.Scene == "Idle" && item.Id == "Battery");
        if (dock is not null)
        {
            _batteryIconWidth.Value = Math.Min(_batteryIconWidth.Maximum, Math.Max(_batteryIconWidth.Minimum, dock.Width));
            _batteryIconHeight.Value = Math.Min(_batteryIconHeight.Maximum, Math.Max(_batteryIconHeight.Minimum, dock.Height));
            _batteryIconTop.Value = Math.Min(_batteryIconTop.Maximum, Math.Max(_batteryIconTop.Minimum, dock.Y));
        }
        var keyboard = _settings.ScreenElements.FirstOrDefault(item => item.Device == "Keyboard" && item.Scene == "Music" && item.Id == "Battery");
        if (keyboard is not null)
        {
            _keyboardBatteryWidth.Value = Math.Min(_keyboardBatteryWidth.Maximum, Math.Max(_keyboardBatteryWidth.Minimum, keyboard.Width));
            _keyboardBatteryHeight.Value = Math.Min(_keyboardBatteryHeight.Maximum, Math.Max(_keyboardBatteryHeight.Minimum, keyboard.Height));
            _keyboardBatteryLeft.Value = Math.Min(_keyboardBatteryLeft.Maximum, Math.Max(_keyboardBatteryLeft.Minimum, keyboard.X));
            _keyboardBatteryTop.Value = Math.Min(_keyboardBatteryTop.Maximum, Math.Max(_keyboardBatteryTop.Minimum, keyboard.Y));
        }
    }
}
