using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace VoiceboxTray;

internal static class Program
{
    private static Mutex? singleInstanceMutex;

    [STAThread]
    private static void Main()
    {
        singleInstanceMutex = new Mutex(true, "VoiceboxTray.SingleInstance", out var createdNew);
        if (!createdNew)
            return;

        ApplicationConfiguration.Initialize();
        try
        {
            Application.Run(new TrayContext());
        }
        finally
        {
            singleInstanceMutex.ReleaseMutex();
            singleInstanceMutex.Dispose();
        }
    }
}

internal sealed class TrayContext : ApplicationContext
{
    private const string VoiceboxExe = @"C:\Program Files\Voicebox\voicebox.exe";
    private const string VoiceboxServerExe = @"C:\Program Files\Voicebox\voicebox-server.exe";
    private const string VoiceboxDataMarker = "sh.voicebox.app";

    private readonly NotifyIcon trayIcon;
    private readonly System.Windows.Forms.Timer statusTimer;
    private Process? voicebox;
    private IntPtr hiddenWindow;
    private bool hiddenByCompanion;
    private bool quitting;

    public TrayContext()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Show Voicebox", null, (_, _) => ShowVoicebox());
        menu.Items.Add("Hide Voicebox", null, (_, _) => HideVoicebox());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Start Voicebox", null, (_, _) => StartVoicebox());
        menu.Items.Add("Restart Voicebox", null, (_, _) => RestartVoicebox());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit Voicebox and Tray", null, (_, _) => QuitEverything());

        trayIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Voicebox",
            Visible = true,
            ContextMenuStrip = menu
        };
        trayIcon.DoubleClick += (_, _) => ShowVoicebox();

        statusTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        statusTimer.Tick += (_, _) => RefreshState();
        statusTimer.Start();

        StartVoicebox();
    }

    private void StartVoicebox(bool forceFresh = false)
    {
        if (!File.Exists(VoiceboxExe))
        {
            trayIcon.ShowBalloonTip(5000, "Voicebox not found", VoiceboxExe, ToolTipIcon.Error);
            return;
        }

        var existing = FindVoiceboxProcess();
        if (!forceFresh && existing is not null)
        {
            voicebox = existing;
            ShowVoicebox();
            return;
        }

        try
        {
            voicebox = Process.Start(new ProcessStartInfo
            {
                FileName = VoiceboxExe,
                WorkingDirectory = Path.GetDirectoryName(VoiceboxExe)!,
                UseShellExecute = true
            });
            trayIcon.ShowBalloonTip(2000, "Voicebox", "Running in the system tray. Double-click the icon to show it.", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            trayIcon.ShowBalloonTip(5000, "Voicebox could not start", ex.Message, ToolTipIcon.Error);
        }
    }

    private void ShowVoicebox()
    {
        if (hiddenByCompanion && hiddenWindow != IntPtr.Zero && IsWindow(hiddenWindow))
        {
            ShowWindow(hiddenWindow, SW_RESTORE);
            ShowWindow(hiddenWindow, SW_SHOW);
            SetForegroundWindow(hiddenWindow);
            hiddenByCompanion = false;
            return;
        }

        var process = FindVoiceboxProcess() ?? voicebox;
        if (process is null || process.HasExited)
        {
            StartVoicebox();
            return;
        }

        voicebox = process;
        var window = PrimaryWindowForProcess(process.Id);
        if (window == IntPtr.Zero)
        {
            // Voicebox 0.5 can leave the process alive after the main window
            // closes, with only the hidden Dictate window remaining. Recycle
            // that stale desktop process so a new main window is created.
            RestartStaleVoicebox();
            return;
        }

        if (!HasUsableWindow(window))
        {
            RestartStaleVoicebox();
            return;
        }

        ShowWindow(window, SW_RESTORE);
        ShowWindow(window, SW_SHOW);
        SetForegroundWindow(window);
    }

    private void HideVoicebox()
    {
        var process = FindVoiceboxProcess() ?? voicebox;
        if (process is null || process.HasExited)
            return;

        voicebox = process;
        var window = PrimaryWindowForProcess(process.Id);
        if (window != IntPtr.Zero)
        {
            hiddenWindow = window;
            hiddenByCompanion = true;
            ShowWindow(window, SW_HIDE);
        }
    }

    private void RestartVoicebox()
    {
        RestartStaleVoicebox();
    }

    private void RestartStaleVoicebox()
    {
        StopVoiceboxProcesses();

        // taskkill returns before Windows has necessarily reaped every
        // process. Do not call StartVoicebox() until the old root/server tree
        // is gone; otherwise StartVoicebox sees the stale PID and recurses
        // back into ShowVoicebox without ever launching a new UI.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (!HasAnyVoiceboxProcesses())
                break;

            Application.DoEvents();
            Thread.Sleep(100);
        }

        StartVoicebox(forceFresh: true);
    }

    private static bool HasAnyVoiceboxProcesses()
    {
        return Process.GetProcessesByName("voicebox").Any(p =>
                   string.Equals(GetExecutablePath(p), VoiceboxExe, StringComparison.OrdinalIgnoreCase)) ||
               Process.GetProcessesByName("voicebox-server").Any(p =>
                   string.Equals(GetExecutablePath(p), VoiceboxServerExe, StringComparison.OrdinalIgnoreCase));
    }

    private static bool HasUsableWindow(IntPtr window)
    {
        if (window == IntPtr.Zero || !IsWindow(window))
            return false;

        if (!GetWindowRect(window, out var rect))
            return false;

        return rect.Right - rect.Left > 100 && rect.Bottom - rect.Top > 100;
    }

    private void QuitEverything()
    {
        if (quitting)
            return;

        quitting = true;
        statusTimer.Stop();
        trayIcon.Visible = false;
        StopVoiceboxProcesses();
        trayIcon.Dispose();
        ExitThread();
    }

    private void RefreshState()
    {
        if (quitting)
            return;

        var process = FindVoiceboxProcess();
        if (process is not null)
            voicebox = process;
    }

    private static Process? FindVoiceboxProcess()
    {
        try
        {
            return Process.GetProcessesByName("voicebox")
                .FirstOrDefault(p => string.Equals(GetExecutablePath(p), VoiceboxExe, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private static void StopVoiceboxProcesses()
    {
        // The desktop process owns the server and its WebView2 children.
        foreach (var process in Process.GetProcessesByName("voicebox"))
        {
            if (string.Equals(GetExecutablePath(process), VoiceboxExe, StringComparison.OrdinalIgnoreCase))
                RunTaskKill(process.Id);
        }

        // Also handle a server left behind after the desktop process has gone.
        foreach (var process in Process.GetProcessesByName("voicebox-server"))
        {
            if (string.Equals(GetExecutablePath(process), VoiceboxServerExe, StringComparison.OrdinalIgnoreCase))
                RunTaskKill(process.Id);
        }

        // Finally remove only WebView2 instances created for Voicebox. Windows
        // Search and other applications use the same executable but different
        // command-line markers, so they are deliberately excluded.
        const string script = "Get-CimInstance Win32_Process | " +
                              "Where-Object { $_.Name -ieq 'msedgewebview2.exe' -and " +
                              "($_.CommandLine -match 'webview-exe-name=voicebox.exe' -or $_.CommandLine -match 'sh.voicebox.app') } | " +
                              "ForEach-Object { taskkill.exe /PID $_.ProcessId /T /F | Out-Null }";
        try
        {
            using var cleanup = Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            cleanup?.WaitForExit(5000);
        }
        catch
        {
            // The exact Voicebox and server process trees were already handled.
        }

        var sentinel = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "sh.voicebox.app", ".keep-running");
        try { if (File.Exists(sentinel)) File.Delete(sentinel); } catch { }
    }

    private static void RunTaskKill(int pid)
    {
        try
        {
            using var kill = Process.Start(new ProcessStartInfo
            {
                FileName = "taskkill.exe",
                Arguments = $"/PID {pid} /T /F",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            kill?.WaitForExit(5000);
        }
        catch { }
    }

    private static string? GetExecutablePath(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch { return null; }
    }

    private static IntPtr PrimaryWindowForProcess(int processId)
    {
        var result = IntPtr.Zero;
        EnumWindows((handle, _) =>
        {
            GetWindowThreadProcessId(handle, out var owner);
            var title = new StringBuilder(256);
            GetWindowText(handle, title, title.Capacity);
            if (owner == processId &&
                GetWindow(handle, GW_OWNER) == IntPtr.Zero &&
                IsWindowVisible(handle) &&
                !title.ToString().Contains("Voicebox Dictate", StringComparison.OrdinalIgnoreCase))
            {
                result = handle;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return result;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            statusTimer.Dispose();
            trayIcon.Dispose();
        }
        base.Dispose(disposing);
    }

    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
    private const int SW_RESTORE = 9;
    private const uint GW_OWNER = 4;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr extraData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
