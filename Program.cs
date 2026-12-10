using System.Windows.Forms;

namespace SteelOLED;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        // The Arctis transmitter can scramble its OLED if two writers send frames
        // concurrently. All builds of this app share the same per-user mutex so
        // launching a newer copy cannot silently leave an older tray copy writing.
        using var singleInstance = new Mutex(true, @"Local\SteelOLEDCompanion.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance) return;
        DockDiagnostics.BeginSession();

        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Form1());
        singleInstance.ReleaseMutex();
    }    
}
