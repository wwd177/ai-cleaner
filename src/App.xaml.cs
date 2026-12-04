using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;

namespace AICleaner;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private const int SW_RESTORE = 9;

    private static void TryFocusExistingInstance()
    {
        try
        {
            int curPid = Environment.ProcessId;
            string curName = Process.GetCurrentProcess().ProcessName;
            foreach (var p in Process.GetProcessesByName(curName))
            {
                try
                {
                    if (p.Id == curPid) continue;
                    IntPtr hwnd = p.MainWindowHandle;
                    if (hwnd != IntPtr.Zero)
                    {
                        ShowWindow(hwnd, SW_RESTORE);
                        SetForegroundWindow(hwnd);
                        return;
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Route ALL CLI invocations (including unknown/misspelled CLI flags) directly to CliRunner
        // so automation scripts NEVER accidentally hang waiting on an interactive GUI window!
        if (CliRunner.IsCliInvocation(e.Args))
        {
            int code = CliRunner.Run(e.Args);
            Shutdown(code);
            return;
        }

        string? qaDir = (e.Args.Length >= 2 && e.Args[0].Equals("--qa-capture", StringComparison.OrdinalIgnoreCase))
            ? e.Args[1]
            : null;

        // Enforce single GUI instance (skip during headless --qa-capture) so two windows cannot race on settings/cleanups
        if (qaDir == null)
        {
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, @"Local\AICleaner_SingleInstance_GUI_v1", out createdNew);
            if (!createdNew)
            {
                TryFocusExistingInstance();
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
                Shutdown(0);
                return;
            }
        }

        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                Directory.CreateDirectory(SafetyGuard.LogsDir);
                File.AppendAllText(Path.Combine(SafetyGuard.LogsDir, "error.log"),
                    $"[{DateTime.Now:O}] UI: {args.Exception}\n\n", new UTF8Encoding(false));
            }
            catch { }
            MessageBox.Show($"程序遇到异常：{args.Exception.Message}\n详情已写入 logs\\error.log", "AI 清理助手", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var win = new MainWindow(qaDir);
        MainWindow = win;
        win.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch { }
        base.OnExit(e);
    }
}
