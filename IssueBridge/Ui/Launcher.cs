using System.Diagnostics;
using System.Runtime.InteropServices;

namespace IssueBridge.Ui;

/// <summary>Opens the interface as an app window and hides the console when the exe was double-clicked.</summary>
static class Launcher
{
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList(uint[] processList, uint processCount);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    /// <summary>
    /// When started by double-clicking, Windows makes a console just for this process. Hide it,
    /// so only the IssueBridge window shows. When started from a command prompt, leave it alone.
    /// </summary>
    public static void HideOwnConsole()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var ids = new uint[4];
            if (GetConsoleProcessList(ids, (uint)ids.Length) <= 1)
                ShowWindow(GetConsoleWindow(), 0);
        }
        catch { /* cosmetic */ }
    }

    /// <summary>Microsoft Edge in app mode (no tabs or address bar); else the default browser.</summary>
    public static void OpenAppWindow(string url)
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     })
            {
                var edge = Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe");
                if (!File.Exists(edge)) continue;
                try
                {
                    Process.Start(new ProcessStartInfo(edge, $"--app=\"{url}\" --window-size=1360,880") { UseShellExecute = false });
                    return;
                }
                catch { /* fall back to the default browser */ }
            }
        }
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { Console.WriteLine("Open this address in your browser: " + url); }
    }
}
