using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace SteelOLED;

internal static class RoundedCorners
{
    private static readonly ConditionalWeakTable<Control, object> Hooks = new();

    public static void Apply(Control control, int radius)
    {
        if (!Hooks.TryGetValue(control, out _))
        {
            Hooks.Add(control, new object());
            control.Resize += (_, _) => UpdateRegion(control, radius);
            control.Disposed += (_, _) => control.Region?.Dispose();
        }
        UpdateRegion(control, radius);
    }

    private static void UpdateRegion(Control control, int radius)
    {
        if (control.Width < 2 || control.Height < 2) return;
        var diameter = Math.Min(radius * 2, Math.Min(control.Width, control.Height));
        using var path = new GraphicsPath();
        path.AddArc(0, 0, diameter, diameter, 180, 90);
        path.AddArc(control.Width - diameter, 0, diameter, diameter, 270, 90);
        path.AddArc(control.Width - diameter, control.Height - diameter, diameter, diameter, 0, 90);
        path.AddArc(0, control.Height - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        var oldRegion = control.Region;
        control.Region = new Region(path);
        oldRegion?.Dispose();
    }
}

internal static class UiTheme
{
    private static readonly Color DarkBackground = Color.FromArgb(22, 24, 30);
    private static readonly Color DarkSurface = Color.FromArgb(34, 37, 45);
    private static readonly Color DarkText = Color.FromArgb(232, 235, 242);
    private static readonly Color MutedText = Color.FromArgb(164, 170, 182);
    private static readonly Color Accent = Color.FromArgb(72, 190, 179);

    public static void Apply(Form form, bool dark)
    {
        var background = dark ? DarkBackground : SystemColors.Control;
        form.BackColor = background;
        form.ForeColor = dark ? DarkText : SystemColors.ControlText;
        foreach (Control control in form.Controls) ApplyControl(control, dark);
    }

    private static void ApplyControl(Control control, bool dark)
    {
        var background = dark ? DarkBackground : SystemColors.Control;
        var foreground = dark ? DarkText : SystemColors.ControlText;
        control.ForeColor = control is Label && control.ForeColor == Color.DimGray && dark ? MutedText : foreground;
        // Headers and body copy should sit directly on their parent surface, not
        // look like separate filled chips. Keep fills for interactive controls.
        control.BackColor = control switch
        {
            Label => Color.Transparent,
            Button => dark ? DarkSurface : SystemColors.Control,
            TextBox or ComboBox or ListBox or NumericUpDown => dark ? DarkSurface : SystemColors.Window,
            _ => background
        };
        if (control is Button button)
        {
            button.FlatStyle = dark ? FlatStyle.Flat : FlatStyle.Standard;
            button.FlatAppearance.BorderSize = 0;
            button.UseVisualStyleBackColor = !dark;
        }
        foreach (Control child in control.Controls) ApplyControl(child, dark);
    }
}

internal static class AppIcon
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr iconHandle);

    public static Icon Create()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var outline = new Pen(Color.FromArgb(72, 190, 179), 2))
        using (var screen = new SolidBrush(Color.FromArgb(9, 13, 17)))
        using (var tile = new SolidBrush(Color.FromArgb(34, 37, 45)))
        using (var letters = new SolidBrush(Color.FromArgb(225, 248, 245)))
        using (var accent = new Pen(Color.FromArgb(72, 190, 179), 2))
        using (var shape = new GraphicsPath())
        using (var font = new Font("Segoe UI", 16, FontStyle.Bold, GraphicsUnit.Pixel))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.FromArgb(22, 24, 30));
            shape.AddArc(2, 2, 7, 7, 180, 90);
            shape.AddArc(23, 2, 7, 7, 270, 90);
            shape.AddArc(23, 23, 7, 7, 0, 90);
            shape.AddArc(2, 23, 7, 7, 90, 90);
            shape.CloseFigure();
            graphics.FillPath(tile, shape);
            graphics.DrawPath(outline, shape);
            graphics.FillRectangle(screen, 7, 7, 18, 15);
            graphics.DrawString("S", font, letters, 9, 4);
            graphics.DrawLine(accent, 8, 26, 24, 26);
            graphics.DrawLine(accent, 11, 29, 21, 29);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally { DestroyIcon(handle); }
    }
}
