using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace SteelOLED;

/// <summary>Small, local log for diagnosing intermittent transmitter HID failures.</summary>
internal static class DockDiagnostics
{
    private static readonly object Sync = new();
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SteelOLED", "dock-diagnostics.log");
    private static bool SessionWritten;

    public static void BeginSession()
    {
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.WriteAllText(LogPath, CreateSessionHeader());
                SessionWritten = true;
            }
        }
        catch
        {
            // Diagnostics must never prevent the app from starting.
        }
    }

    public static void Write(string message)
    {
        try
        {
            lock (Sync)
            {
                var directory = Path.GetDirectoryName(LogPath)!;
                Directory.CreateDirectory(directory);
                var info = new FileInfo(LogPath);
                if (info.Exists && info.Length > 1_000_000)
                    File.WriteAllText(LogPath, CreateSessionHeader() + $"[{DateTimeOffset.Now:O}] Log rotated after reaching 1 MB.{Environment.NewLine}");
                if (!SessionWritten)
                {
                    File.WriteAllText(LogPath, CreateSessionHeader());
                    SessionWritten = true;
                }
                File.AppendAllText(LogPath,
                    $"[{DateTimeOffset.Now:O}] [PID {Process.GetCurrentProcess().Id}, thread {Environment.CurrentManagedThreadId}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Diagnostics must never interfere with OLED writes or recovery.
        }
    }

    private static string CreateSessionHeader() =>
        $"[{DateTimeOffset.Now:O}] [PID {Process.GetCurrentProcess().Id}] App session started; executable={Assembly.GetExecutingAssembly().Location}{Environment.NewLine}";

    public static void Open()
    {
        Write("Diagnostics opened from the tray menu.");
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "notepad.exe",
                Arguments = $"\"{LogPath}\"",
                UseShellExecute = false
            });
        }
        catch
        {
            // The file remains available at %LOCALAPPDATA%\SteelOLED\dock-diagnostics.log.
        }
    }
}
