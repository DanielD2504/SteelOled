using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace SteelOLED;

internal sealed class ScreenLayoutElement
{
    public string Device { get; set; } = "Dock";
    public string Scene { get; set; } = "Idle";
    public string Id { get; set; } = "Clock";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 32;
    public int Height { get; set; } = 12;
    public bool Visible { get; set; } = true;
    public string Alignment { get; set; } = "Left";
    public override string ToString() => $"{ScreenElementCatalog.Label(Id)}  ·  {X},{Y}  {Width}×{Height}";
    public ScreenLayoutElement Copy() => new()
    {
        Device = Device, Scene = Scene, Id = Id, X = X, Y = Y,
        Width = Width, Height = Height, Visible = Visible, Alignment = Alignment
    };
}

internal sealed class ScreenFrame
{
    public string Device { get; set; } = "Dock";
    public string Scene { get; set; } = "Idle";
    public List<ScreenLayoutElement> Elements { get; set; } = new();
    public Dictionary<string, string> Text { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int? BatteryBars { get; set; }
    public double? Progress { get; set; }
    public long HeadlineOffset { get; set; }
    public long DetailOffset { get; set; }
}

internal static class ScreenElementCatalog
{
    public static readonly string[] All = ["Clock", "Date", "Divider", "Battery", "Sender", "Message", "App", "Title", "Artist", "Progress"];

    public static string Label(string id) => id switch
    {
        "Clock" => "Clock", "Date" => "Date", "Divider" => "Divider line", "Battery" => "Headset battery",
        "Sender" => "Notification sender", "Message" => "Notification message", "App" => "App / channel",
        "Title" => "Song title", "Artist" => "Artist", "Progress" => "Playback progress", _ => id
    };

    public static ScreenLayoutElement Create(string device, string scene, string id, int width, int height)
    {
        var rect = (device, scene, id) switch
        {
            ("Keyboard", "Idle", "Clock") => (3, 3, 122, 17),
            ("Keyboard", "Idle", "Date") => (3, 27, 122, 11),
            ("Keyboard", "Idle", "Divider") => (3, 23, 122, 1),
            ("Keyboard", "Music", "Clock") => (3, 3, 100, 17),
            ("Keyboard", "Music", "Date") => (3, 27, 122, 11),
            ("Keyboard", "Music", "Divider") => (3, 23, 122, 1),
            ("Keyboard", "Music", "Battery") => (107, 2, 18, 8),
            ("Keyboard", "Notification", "Sender") => (3, 3, 122, 17),
            ("Keyboard", "Notification", "Message") => (3, 27, 122, 11),
            ("Keyboard", "Notification", "Divider") => (3, 23, 122, 1),
            ("Dock", "Idle", "Clock") => (30, 5, 95, 19),
            ("Dock", "Idle", "Date") => (3, 32, 122, 13),
            ("Dock", "Idle", "Divider") => (3, 27, 122, 1),
            ("Dock", "Idle", "Battery") => (3, 9, 24, 11),
            ("Dock", "Music", "Title") => (3, 5, 122, 19),
            ("Dock", "Music", "Artist") => (3, 32, 122, 13),
            ("Dock", "Music", "Progress") => (4, 42, 120, 4),
            ("Dock", "Notification", "Sender") => (3, 5, 122, 19),
            ("Dock", "Notification", "App") => (3, 32, 122, 13),
            ("Dock", _, "Battery") => (3, 9, 24, 11),
            ("Keyboard", _, "Battery") => (107, 2, 18, 8),
            (_, _, "Divider") => (3, height / 2, width - 6, 1),
            (_, _, "Progress") => (4, height - 6, width - 8, 4),
            (_, _, "Artist" or "Date" or "Message" or "App") => (3, height - 16, width - 6, 12),
            _ => (3, 3, width - 6, 18)
        };
        return new ScreenLayoutElement { Device = device, Scene = scene, Id = id, X = rect.Item1, Y = rect.Item2, Width = rect.Item3, Height = rect.Item4 };
    }
}

internal static class ScreenLayoutDefaults
{
    public static List<ScreenLayoutElement> Create()
    {
        var result = new List<ScreenLayoutElement>();
        Add(result, "Keyboard", "Idle", "Clock", "Divider", "Date");
        Add(result, "Keyboard", "Music", "Clock", "Divider", "Date", "Battery");
        Add(result, "Keyboard", "Notification", "Sender", "Divider", "Message");
        Add(result, "Dock", "Idle", "Battery", "Clock", "Divider", "Date");
        Add(result, "Dock", "Music", "Title", "Artist", "Progress");
        Add(result, "Dock", "Notification", "Sender", "App");
        return result;
    }

    private static void Add(List<ScreenLayoutElement> into, string device, string scene, params string[] ids)
    {
        var (width, height) = device == "Keyboard" ? (128, 40) : (128, 48);
        foreach (var id in ids) into.Add(ScreenElementCatalog.Create(device, scene, id, width, height));
    }

    public static List<ScreenLayoutElement> For(CompanionSettings settings, string device, string scene)
    {
        settings.ScreenElements ??= Create();
        return settings.ScreenElements.Where(e => e.Device == device && e.Scene == scene).ToList();
    }
}

internal static class ScreenLayoutRenderer
{
    public static void Draw(Graphics g, int width, int height, ScreenFrame frame, int shiftX = 0, int shiftY = 0, bool preview = false, string? selectedId = null, bool guides = false)
    {
        if (preview) DrawGuides(g, width, height, frame.Elements, selectedId, guides);
        foreach (var item in frame.Elements)
        {
            var rect = new Rectangle(item.X + shiftX, item.Y + shiftY, Math.Max(1, item.Width), Math.Max(1, item.Height));
            if (!item.Visible && !(preview && item.Id == selectedId)) continue;
            if (item.Id == "Divider")
            {
                using var pen = new Pen(item.Visible ? Color.White : Color.DimGray, 1);
                g.DrawLine(pen, rect.Left, rect.Top + rect.Height / 2, rect.Right - 1, rect.Top + rect.Height / 2);
            }
            else if (item.Id == "Battery")
            {
                if (!preview && frame.BatteryBars is null) continue;
                var bars = Math.Min(4, Math.Max(0, frame.BatteryBars ?? 3));
                ArctisProDisplay.DrawBatteryIcon(g, Brushes.White, bars, 0, 0,
                    rect.Width, rect.Height, rect.Top, rect.Left);
            }
            else if (item.Id == "Progress")
            {
                if (!preview && frame.Progress is null) continue;
                var y = rect.Top + rect.Height / 2;
                using var pen = new Pen(item.Visible ? Color.DimGray : Color.DarkGray, 1);
                g.DrawLine(pen, rect.Left, y, rect.Right - 1, y);
                var value = Math.Min(1, Math.Max(0, frame.Progress ?? (preview ? 0.62 : 0)));
                var marker = rect.Left + (int)Math.Round((rect.Width - 1) * value);
                using var brush = new SolidBrush(item.Visible ? Color.White : Color.Gray);
                g.FillRectangle(brush, marker - 2, y - 2, 5, 5);
            }
            else
            {
                var value = frame.Text.TryGetValue(item.Id, out var text) ? text : PreviewText(item.Id);
                if (string.IsNullOrEmpty(value)) continue;
                var large = item.Id is "Clock" or "Sender" or "Title";
                var size = frame.Device == "Keyboard" ? (large ? 12 : 9) : (large ? 15 : 9);
                using var font = new Font(item.Id == "Date" || item.Id == "Artist" || item.Id == "Message" || item.Id == "App" ? "Consolas" : "Segoe UI",
                    size, large ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(item.Visible ? Color.White : Color.DimGray);
                // Time is a fixed status readout. Never inherit the song/notification
                // marquee offset; a user-sized clock field should remain stationary.
                var offset = item.Id == "Clock" ? 0
                    : item.Id is "Sender" or "Title" ? frame.HeadlineOffset
                    : item.Id is "Date" or "Message" or "Artist" or "App" ? frame.DetailOffset
                    : 0;
                DrawScrollingLine(g, value, font, brush, rect, offset, item.Alignment);
            }
            if (preview && item.Id == selectedId)
            {
                using var pen = new Pen(Color.FromArgb(255, 86, 190, 255), 1) { DashStyle = DashStyle.Dash };
                var hitBounds = GetSelectionBounds(g, frame, item, rect);
                g.DrawRectangle(pen, hitBounds);
            }
        }
    }

    private static void DrawGuides(Graphics g, int width, int height, List<ScreenLayoutElement> elements, string? selected, bool guides)
    {
        var state = g.Save();
        g.SetClip(new Rectangle(0, 0, width, height));
        if (guides)
        {
            using var grid = new Pen(Color.FromArgb(30, Color.White), 1);
            for (var x = 8; x < width; x += 8) g.DrawLine(grid, x, 0, x, height);
            for (var y = 8; y < height; y += 8) g.DrawLine(grid, 0, y, width, y);
            using var center = new Pen(Color.FromArgb(110, 80, 210, 255), 1) { DashStyle = DashStyle.Dash };
            g.DrawLine(center, width / 2, 0, width / 2, height);
            g.DrawLine(center, 0, height / 2, width, height / 2);
            using var margins = new Pen(Color.FromArgb(60, 80, 210, 255), 1);
            g.DrawRectangle(margins, 1, 1, width - 3, height - 3);
        }
        g.Restore(state);
    }

    private static string PreviewText(string id) => id switch
    {
        "Clock" => "13:45", "Date" => "SAT  07 NOV", "Sender" => "KORUPT:",
        "Message" => "Example message scrolls here", "App" => "DISCORD · Helper-Chat",
        "Title" => "Song title preview", "Artist" => "Artist name", _ => ""
    };

    public static Rectangle GetSelectionBounds(Graphics g, ScreenFrame frame, ScreenLayoutElement item, Rectangle rect)
    {
        if (item.Id == "Divider")
        {
            var center = rect.Top + rect.Height / 2;
            return new Rectangle(rect.Left, center - 3, Math.Max(1, rect.Width), 7);
        }
        if (item.Id is "Clock" or "Date" or "Sender" or "Message" or "App" or "Title" or "Artist")
        {
            var value = frame.Text.TryGetValue(item.Id, out var text) ? text : PreviewText(item.Id);
            if (!string.IsNullOrEmpty(value))
            {
                var large = item.Id is "Clock" or "Sender" or "Title";
                var size = frame.Device == "Keyboard" ? (large ? 12 : 9) : (large ? 15 : 9);
                using var font = new Font(item.Id is "Date" or "Artist" or "Message" or "App" ? "Consolas" : "Segoe UI",
                    size, large ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                var textWidth = g.MeasureString(new string(value.Where(c => !char.IsControl(c)).ToArray()), font).Width;
                var shownWidth = textWidth > rect.Width ? rect.Width : Math.Max(8, (int)Math.Ceiling(textWidth) + 3);
                var left = item.Alignment switch
                {
                    "Center" when shownWidth < rect.Width => rect.Left + (rect.Width - shownWidth) / 2,
                    "Right" when shownWidth < rect.Width => rect.Right - shownWidth,
                    _ => rect.Left
                };
                var height = Math.Min(rect.Height, Math.Max(7, (int)Math.Ceiling(font.GetHeight(g)) + 2));
                return new Rectangle(left, rect.Top, Math.Max(1, shownWidth), Math.Max(1, height));
            }
        }
        return rect;
    }

    private static void DrawScrollingLine(Graphics g, string value, Font font, Brush brush, Rectangle bounds, long offset, string alignment)
    {
        var clean = new string(value.Where(c => !char.IsControl(c)).ToArray());
        if (clean.Length == 0 || bounds.Width <= 0 || bounds.Height <= 0) return;
        var textWidth = g.MeasureString(clean, font).Width;
        if (textWidth <= bounds.Width)
        {
            using var format = new StringFormat { Alignment = alignment switch
            {
                "Center" => StringAlignment.Center,
                "Right" => StringAlignment.Far,
                _ => StringAlignment.Near
            }, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.None };
            g.DrawString(clean, font, brush, bounds, format);
            return;
        }
        var cycleWidth = Math.Max(1, (int)textWidth + 28);
        var x = bounds.Left - offset % cycleWidth;
        var state = g.Save();
        g.SetClip(bounds);
        g.DrawString(clean, font, brush, x, bounds.Top);
        g.DrawString(clean, font, brush, x + cycleWidth, bounds.Top);
        g.Restore(state);
    }

    public static int Clamp(int value, int min, int max) => Math.Min(max, Math.Max(min, value));
}

internal sealed class LayoutEditorDialog : Form
{
    private readonly List<ScreenLayoutElement> _elements;
    private readonly ComboBox _device = new();
    private readonly ComboBox _scene = new();
    private readonly CheckedListBox _elementList = new();
    private readonly ComboBox _addElement = new();
    private readonly NumericUpDown _elementWidth = new();
    private readonly NumericUpDown _elementHeight = new();
    private readonly ComboBox _textAlignment = new();
    private readonly LayoutPreviewControl _preview = new();
    private readonly CheckBox _guides = new();
    private readonly Label _position = new();
    private int _selected = -1;
    private bool _syncingSizeControls;
    private const int FrameWidth = 128;
    public event Action<List<ScreenLayoutElement>>? LayoutCommitted;
    public event EventHandler? CancelRequested;
    public List<ScreenLayoutElement> EditedElements => _elements.Select(e => e.Copy()).ToList();

    public LayoutEditorDialog(IEnumerable<ScreenLayoutElement> elements, bool darkMode, bool embedded = false)
    {
        _elements = elements.Select(e => e.Copy()).ToList();
        Text = "OLED Layout Designer";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = embedded ? FormBorderStyle.None : FormBorderStyle.FixedDialog;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(820, 500);
        var deviceLabel = new Label { Text = "Display", AutoSize = true, Location = new Point(18, 20) };
        _device.SetBounds(82, 15, 150, 28);
        _device.DropDownStyle = ComboBoxStyle.DropDownList;
        _device.Items.AddRange(["Keyboard", "Dock"]);
        _device.SelectedIndex = 0;
        var sceneLabel = new Label { Text = "Screen", AutoSize = true, Location = new Point(250, 20) };
        _scene.SetBounds(300, 15, 165, 28);
        _scene.DropDownStyle = ComboBoxStyle.DropDownList;
        _scene.Items.AddRange(["Idle", "Music", "Notification"]);
        _scene.SelectedIndex = 0;
        _guides.Text = "Alignment guides + 8 px grid";
        _guides.Checked = true;
        _guides.SetBounds(18, 54, 230, 24);
        _preview.SetBounds(18, 84, 512, 280);
        RoundedCorners.Apply(_preview, 12);
        _elementList.SetBounds(550, 50, 250, 205);
        _elementList.CheckOnClick = true;
        var addLabel = new Label { Text = "Add element", AutoSize = true, Location = new Point(550, 267) };
        _addElement.SetBounds(550, 289, 165, 28);
        _addElement.DropDownStyle = ComboBoxStyle.DropDownList;
        _addElement.Items.AddRange(ScreenElementCatalog.All.Select(ScreenElementCatalog.Label).Cast<object>().ToArray());
        _addElement.SelectedIndex = 0;
        var add = new Button { Text = "Add", Bounds = new Rectangle(722, 288, 78, 29) };
        var remove = new Button { Text = "Remove", Bounds = new Rectangle(550, 322, 92, 29) };
        var widthLabel = new Label { Text = "W", AutoSize = true, Location = new Point(650, 329) };
        ConfigureSizeControl(_elementWidth, 670, 322, 128);
        var heightLabel = new Label { Text = "H", AutoSize = true, Location = new Point(730, 329) };
        ConfigureSizeControl(_elementHeight, 750, 322, 48);
        var alignmentLabel = new Label { Text = "Text align", AutoSize = true, Location = new Point(550, 344) };
        _textAlignment.SetBounds(620, 339, 180, 26);
        _textAlignment.DropDownStyle = ComboBoxStyle.DropDownList;
        _textAlignment.Items.AddRange(["Left", "Center", "Right"]);
        _textAlignment.SelectedIndex = 0;
        var alignLeft = new Button { Text = "Left", Bounds = new Rectangle(550, 367, 76, 29) };
        var alignCenter = new Button { Text = "Center X", Bounds = new Rectangle(632, 367, 82, 29) };
        var alignRight = new Button { Text = "Right", Bounds = new Rectangle(720, 367, 80, 29) };
        var alignTop = new Button { Text = "Top", Bounds = new Rectangle(550, 402, 76, 29) };
        var alignMiddle = new Button { Text = "Center Y", Bounds = new Rectangle(632, 402, 82, 29) };
        var alignBottom = new Button { Text = "Bottom", Bounds = new Rectangle(720, 402, 80, 29) };
        _position.SetBounds(18, 374, 512, 22);
        _position.ForeColor = Color.DimGray;
        var hint = new Label { Text = "Drag items in the preview. Add/remove them per screen. Center guides and grid are preview-only.", Bounds = new Rectangle(18, 405, 510, 36), ForeColor = Color.DimGray };
        var save = new Button { Text = "Apply layout", Bounds = new Rectangle(602, 454, 106, 30), DialogResult = embedded ? DialogResult.None : DialogResult.OK, Tag = "primary" };
        var cancel = new Button { Text = "Back", Bounds = new Rectangle(712, 454, 88, 30), DialogResult = embedded ? DialogResult.None : DialogResult.Cancel };
        Controls.AddRange([deviceLabel, _device, sceneLabel, _scene, _guides, _preview, _elementList, addLabel, _addElement, add, remove,
            widthLabel, _elementWidth, heightLabel, _elementHeight, alignmentLabel, _textAlignment,
            alignLeft, alignCenter, alignRight, alignTop, alignMiddle, alignBottom, _position, hint, save, cancel]);
        AcceptButton = save;
        CancelButton = cancel;
        _device.SelectedIndexChanged += (_, _) => RefreshLayout();
        _scene.SelectedIndexChanged += (_, _) => RefreshLayout();
        _guides.CheckedChanged += (_, _) => { _preview.Guides = _guides.Checked; _preview.Invalidate(); };
        _elementList.SelectedIndexChanged += (_, _) => SelectElement(_elementList.SelectedIndex);
        _elementWidth.ValueChanged += (_, _) => UpdateSelectedSize();
        _elementHeight.ValueChanged += (_, _) => UpdateSelectedSize();
        _textAlignment.SelectedIndexChanged += (_, _) => UpdateSelectedAlignment();
        _elementList.ItemCheck += (_, e) =>
        {
            var item = CurrentElements.ElementAtOrDefault(e.Index);
            if (item is null) return;
            item.Visible = e.NewValue == CheckState.Checked;
            _preview.Invalidate();
        };
        _preview.ElementSelected += SelectElement;
        _preview.ElementMoved += _ => RefreshElementList(keepSelection: true);
        save.Click += (_, _) => LayoutCommitted?.Invoke(EditedElements);
        cancel.Click += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);
        add.Click += (_, _) => AddElement();
        remove.Click += (_, _) => RemoveElement();
        alignLeft.Click += (_, _) => Align("left");
        alignCenter.Click += (_, _) => Align("centerX");
        alignRight.Click += (_, _) => Align("right");
        alignTop.Click += (_, _) => Align("top");
        alignMiddle.Click += (_, _) => Align("centerY");
        alignBottom.Click += (_, _) => Align("bottom");
        UiTheme.Apply(this, darkMode);
        RefreshLayout();
    }

    private int CurrentHeight => _device.SelectedItem?.ToString() == "Keyboard" ? 40 : 48;
    private List<ScreenLayoutElement> CurrentElements => _elements.Where(e => e.Device == _device.SelectedItem?.ToString() && e.Scene == _scene.SelectedItem?.ToString()).ToList();

    private void RefreshLayout()
    {
        _preview.Device = _device.SelectedItem?.ToString() ?? "Keyboard";
        _preview.Scene = _scene.SelectedItem?.ToString() ?? "Idle";
        _preview.ScreenHeight = CurrentHeight;
        RefreshElementList();
    }

    private void RefreshElementList(bool keepSelection = false)
    {
        var selectedItem = keepSelection ? _elementList.SelectedItem as ScreenLayoutElement : null;
        _elementList.BeginUpdate();
        _elementList.Items.Clear();
        foreach (var item in CurrentElements) _elementList.Items.Add(item, item.Visible);
        if (selectedItem is not null)
        {
            var index = CurrentElements.IndexOf(selectedItem);
            if (index >= 0) _elementList.SelectedIndex = index;
        }
        _elementList.EndUpdate();
        _preview.Elements = CurrentElements;
        _preview.SelectedElementIndex = _elementList.SelectedIndex;
        _preview.Invalidate();
    }

    private void SelectElement(int index)
    {
        _selected = index;
        _elementList.SelectedIndex = index >= 0 && index < _elementList.Items.Count ? index : -1;
        _preview.SelectedElementIndex = index;
        var item = CurrentElements.ElementAtOrDefault(index);
        _position.Text = item is null ? "Select or drag an item to adjust its position." : $"X {item.X}   Y {item.Y}   Width {item.Width}   Height {item.Height}";
        _syncingSizeControls = true;
        if (item is not null)
        {
            _elementWidth.Value = Math.Min(_elementWidth.Maximum, Math.Max(_elementWidth.Minimum, item.Width));
            _elementHeight.Value = Math.Min(_elementHeight.Maximum, Math.Max(_elementHeight.Minimum, item.Height));
            _textAlignment.SelectedItem = item.Alignment;
        }
        else
        {
            _elementWidth.Value = _elementWidth.Minimum;
            _elementHeight.Value = _elementHeight.Minimum;
        }
        _syncingSizeControls = false;
        _preview.Invalidate();
    }

    private static void ConfigureSizeControl(NumericUpDown control, int x, int y, int max)
    {
        control.SetBounds(x, y, 52, 27);
        control.Minimum = 1;
        control.Maximum = max;
    }

    private void UpdateSelectedSize()
    {
        if (_syncingSizeControls) return;
        var item = CurrentElements.ElementAtOrDefault(_selected);
        if (item is null) return;
        item.Width = Math.Min((int)_elementWidth.Value, FrameWidth - item.X);
        item.Height = Math.Min((int)_elementHeight.Value, CurrentHeight - item.Y);
        _syncingSizeControls = true;
        _elementWidth.Value = Math.Min(_elementWidth.Maximum, Math.Max(_elementWidth.Minimum, item.Width));
        _elementHeight.Value = Math.Min(_elementHeight.Maximum, Math.Max(_elementHeight.Minimum, item.Height));
        _syncingSizeControls = false;
        _position.Text = $"X {item.X}   Y {item.Y}   Width {item.Width}   Height {item.Height}";
        _preview.Invalidate();
        RefreshElementList(keepSelection: true);
    }

    private void UpdateSelectedAlignment()
    {
        if (_syncingSizeControls) return;
        var item = CurrentElements.ElementAtOrDefault(_selected);
        if (item is null || _textAlignment.SelectedItem is null) return;
        item.Alignment = _textAlignment.SelectedItem.ToString()!;
        _preview.Invalidate();
    }

    private void AddElement()
    {
        var id = ScreenElementCatalog.All[_addElement.SelectedIndex];
        var existing = CurrentElements.FirstOrDefault(e => e.Id == id);
        if (existing is null)
        {
            var element = ScreenElementCatalog.Create(_preview.Device, _preview.Scene, id, FrameWidth, CurrentHeight);
            _elements.Add(element);
            RefreshElementList();
            SelectElement(CurrentElements.IndexOf(element));
        }
        else
        {
            existing.Visible = true;
            RefreshElementList();
            SelectElement(CurrentElements.IndexOf(existing));
        }
    }

    private void RemoveElement()
    {
        var item = CurrentElements.ElementAtOrDefault(_selected);
        if (item is null) return;
        item.Visible = false;
        RefreshElementList(keepSelection: true);
        _elementList.SelectedIndex = _selected;
    }

    private void Align(string mode)
    {
        var item = CurrentElements.ElementAtOrDefault(_selected);
        if (item is null) return;
        if (mode == "left") item.X = 0;
        else if (mode == "centerX") item.X = (FrameWidth - item.Width) / 2;
        else if (mode == "right") item.X = FrameWidth - item.Width;
        else if (mode == "top") item.Y = 0;
        else if (mode == "centerY") item.Y = (CurrentHeight - item.Height) / 2;
        else if (mode == "bottom") item.Y = CurrentHeight - item.Height;
        item.X = ScreenLayoutRenderer.Clamp(item.X, 0, FrameWidth - Math.Min(item.Width, FrameWidth));
        item.Y = ScreenLayoutRenderer.Clamp(item.Y, 0, CurrentHeight - Math.Min(item.Height, CurrentHeight));
        RefreshElementList(keepSelection: true);
        SelectElement(_selected);
    }
}

internal sealed class LayoutPreviewControl : Control
{
    private const int FrameWidth = 128;
    private List<ScreenLayoutElement> _elements = new();
    private int _selectedElementIndex = -1;
    private Point _grabOffset;
    private bool _dragging;
    public event Action<int>? ElementSelected;
    public event Action<int>? ElementMoved;
    public string Device { get; set; } = "Keyboard";
    public string Scene { get; set; } = "Idle";
    public int ScreenHeight { get; set; } = 40;
    public bool Guides { get; set; } = true;
    public List<ScreenLayoutElement> Elements { get => _elements; set { _elements = value; Invalidate(); } }
    public int SelectedElementIndex { get => _selectedElementIndex; set { _selectedElementIndex = value; Invalidate(); } }

    public LayoutPreviewControl()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(32, 34, 38);
        Cursor = Cursors.SizeAll;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.Clear(BackColor);
        var scale = Math.Min((Width - 26f) / FrameWidth, (Height - 26f) / ScreenHeight);
        var left = (Width - FrameWidth * scale) / 2f;
        var top = (Height - ScreenHeight * scale) / 2f;
        var target = new RectangleF(left, top, FrameWidth * scale, ScreenHeight * scale);
        using (var black = new SolidBrush(Color.Black)) e.Graphics.FillRectangle(black, target);
        using (var border = new Pen(Color.FromArgb(125, 130, 138), 1)) e.Graphics.DrawRectangle(border, target.X, target.Y, target.Width, target.Height);
        var state = e.Graphics.Save();
        e.Graphics.TranslateTransform(left, top);
        e.Graphics.ScaleTransform(scale, scale);
        e.Graphics.SmoothingMode = SmoothingMode.None;
        var frame = new ScreenFrame
        {
            Device = Device, Scene = Scene, Elements = _elements,
            BatteryBars = 3, Progress = .62,
            HeadlineOffset = 0, DetailOffset = 0
        };
        ScreenLayoutRenderer.Draw(e.Graphics, FrameWidth, ScreenHeight, frame, preview: true,
            selectedId: _elements.ElementAtOrDefault(_selectedElementIndex)?.Id, guides: Guides);
        e.Graphics.Restore(state);
        using var caption = new SolidBrush(Color.FromArgb(200, 220, 225, 232));
        using var small = new Font("Segoe UI", 8, FontStyle.Regular, GraphicsUnit.Point);
        e.Graphics.DrawString($"{Device} · 128 × {ScreenHeight} px · drag elements", small, caption, 8, 6);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        var (scale, left, top) = Transform;
        var px = (e.X - left) / scale;
        var py = (e.Y - top) / scale;
        if (px < 0 || px >= FrameWidth || py < 0 || py >= ScreenHeight)
        {
            _selectedElementIndex = -1;
            _dragging = false;
            ElementSelected?.Invoke(-1);
            Invalidate();
            return;
        }
        var hit = -1;
        using var measureBitmap = new Bitmap(1, 1);
        using var measure = Graphics.FromImage(measureBitmap);
        var frame = new ScreenFrame { Device = Device, Scene = Scene, Elements = _elements, BatteryBars = 3, Progress = .62 };
        for (var i = _elements.Count - 1; i >= 0; i--)
        {
            var item = _elements[i];
            if (!item.Visible) continue;
            var bounds = ScreenLayoutRenderer.GetSelectionBounds(measure, frame, item,
                new Rectangle(item.X, item.Y, Math.Max(1, item.Width), Math.Max(1, item.Height)));
            if (px >= bounds.Left && px < bounds.Right && py >= bounds.Top && py < bounds.Bottom) { hit = i; break; }
        }
        _selectedElementIndex = hit;
        _dragging = hit >= 0;
        if (_dragging)
        {
            var item = _elements[hit];
            _grabOffset = new Point((int)px - item.X, (int)py - item.Y);
        }
        ElementSelected?.Invoke(hit);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || _selectedElementIndex < 0 || e.Button != MouseButtons.Left) return;
        var (scale, left, top) = Transform;
        var item = _elements[_selectedElementIndex];
        var px = (int)Math.Round((e.X - left) / scale) - _grabOffset.X;
        var py = (int)Math.Round((e.Y - top) / scale) - _grabOffset.Y;
        item.X = Snap(px, item.Width, FrameWidth);
        item.Y = Snap(py, item.Height, ScreenHeight);
        Invalidate();
        ElementMoved?.Invoke(_selectedElementIndex);
    }

    protected override void OnMouseUp(MouseEventArgs e) { _dragging = false; base.OnMouseUp(e); }

    private (float Scale, float Left, float Top) Transform
    {
        get
        {
            var scale = Math.Min((Width - 26f) / FrameWidth, (Height - 26f) / ScreenHeight);
            return (scale, (Width - FrameWidth * scale) / 2f, (Height - ScreenHeight * scale) / 2f);
        }
    }

    private static int Snap(int value, int size, int max)
    {
        value = ScreenLayoutRenderer.Clamp(value, 0, max - Math.Min(size, max));
        if (Math.Abs(value) <= 1) return 0;
        if (Math.Abs(value + size - max) <= 1) return max - size;
        var center = (max - size) / 2;
        if (Math.Abs(value - center) <= 1) return center;
        return value;
    }
}
