using System.Threading;
using System.Windows;
using System.Windows.Media;
using TodayTodo.Models;
using TodayTodo.Services;

namespace TodayTodo;

public partial class App : Application
{
    private const string MutexName = "Global\\TodayTodo_SingleInstance_Mutex_v1";
    private const string ActivateEventName = "Global\\TodayTodo_Activate_Event_v1";
    private const string ReloadEventName = "Global\\TodayTodo_Reload_Event_v1";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private EventWaitHandle? _reloadEvent;
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Handle CLI mode (e.g. TodayTodo.exe --add "Task title" --priority high [--show])
        if (TryHandleCliArgs(e.Args, out int exitCode))
        {
            Shutdown(exitCode);
            return;
        }

        _singleInstanceMutex = new Mutex(true, MutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            SignalEvent(ActivateEventName);
            Shutdown();
            return;
        }

        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _reloadEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ReloadEventName);
        StartIpcListeners();

        _mainWindow = new MainWindow();
        MainWindow = _mainWindow;
        _mainWindow.Show();
    }

    private static bool TryHandleCliArgs(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0) return false;

        string? titleToAdd = null;
        var priority = TodoPriority.Medium;
        bool shouldShow = false;

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if ((arg.Equals("--add", StringComparison.OrdinalIgnoreCase) ||
                 arg.Equals("-a", StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Length)
            {
                titleToAdd = args[++i];
            }
            else if ((arg.Equals("--priority", StringComparison.OrdinalIgnoreCase) ||
                      arg.Equals("-p", StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Length)
            {
                priority = ParsePriority(args[++i]);
            }
            else if (arg.Equals("--show", StringComparison.OrdinalIgnoreCase))
            {
                shouldShow = true;
            }
        }

        if (titleToAdd is null) return false;

        if (string.IsNullOrWhiteSpace(titleToAdd))
        {
            exitCode = 1;
            return true;
        }

        var storage = new TodoStorageService();
        storage.AddItemExternal(titleToAdd, priority);
        SignalEvent(ReloadEventName);

        if (shouldShow)
        {
            SignalEvent(ActivateEventName);
        }

        return true;
    }

    private static TodoPriority ParsePriority(string raw)
    {
        return raw.Trim().ToLowerInvariant() switch
        {
            "high" or "h" or "2" or "高" => TodoPriority.High,
            "low" or "l" or "0" or "低" => TodoPriority.Low,
            _ => TodoPriority.Medium
        };
    }

    private static void SignalEvent(string eventName)
    {
        try
        {
            using var existingEvent = EventWaitHandle.OpenExisting(eventName);
            existingEvent.Set();
        }
        catch
        {
            // No running instance listening
        }
    }

    private void StartIpcListeners()
    {
        var activateThread = new Thread(() =>
        {
            while (_activateEvent is not null)
            {
                try
                {
                    if (_activateEvent.WaitOne())
                    {
                        Dispatcher.BeginInvoke(() => _mainWindow?.RestoreFromBackground());
                    }
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "SingleInstanceActivationListener"
        };
        activateThread.Start();

        var reloadThread = new Thread(() =>
        {
            while (_reloadEvent is not null)
            {
                try
                {
                    if (_reloadEvent.WaitOne())
                    {
                        Dispatcher.BeginInvoke(() => _mainWindow?.ReloadItemsFromDisk());
                    }
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "ExternalReloadListener"
        };
        reloadThread.Start();
    }

    public static void ApplyTheme(bool isDark)
    {
        var res = Current.Resources;
        if (isDark)
        {
            res["WindowBgBrush"] = BrushFrom("#EE171A23");
            res["WindowBorderBrush"] = BrushFrom("#38FFFFFF");
            res["HeaderDividerBrush"] = BrushFrom("#1AFFFFFF");
            res["CardBgBrush"] = BrushFrom("#12FFFFFF");
            res["CardHoverBgBrush"] = BrushFrom("#1FFFFFFF");
            res["InputBgBrush"] = BrushFrom("#18FFFFFF");
            res["InputBorderBrush"] = BrushFrom("#2EFFFFFF");
            res["PrimaryTextBrush"] = BrushFrom("#F3F4F6");
            res["SecondaryTextBrush"] = BrushFrom("#9CA3AF");
            res["AccentBrush"] = BrushFrom("#6366F1");
            res["AccentSoftBrush"] = BrushFrom("#336366F1");
            res["ProgressTrackBrush"] = BrushFrom("#22FFFFFF");
            res["BannerBgBrush"] = BrushFrom("#266366F1");
            res["ScrollThumbBrush"] = BrushFrom("#38FFFFFF");
            res["CarryBadgeBgBrush"] = BrushFrom("#2DF59E0B");
            res["CarryBadgeTextBrush"] = BrushFrom("#FBBF24");
        }
        else
        {
            res["WindowBgBrush"] = BrushFrom("#F4F8FAFC");
            res["WindowBorderBrush"] = BrushFrom("#260F172A");
            res["HeaderDividerBrush"] = BrushFrom("#140F172A");
            res["CardBgBrush"] = BrushFrom("#B8FFFFFF");
            res["CardHoverBgBrush"] = BrushFrom("#E8FFFFFF");
            res["InputBgBrush"] = BrushFrom("#DCFFFFFF");
            res["InputBorderBrush"] = BrushFrom("#220F172A");
            res["PrimaryTextBrush"] = BrushFrom("#1E293B");
            res["SecondaryTextBrush"] = BrushFrom("#64748B");
            res["AccentBrush"] = BrushFrom("#4F46E5");
            res["AccentSoftBrush"] = BrushFrom("#224F46E5");
            res["ProgressTrackBrush"] = BrushFrom("#180F172A");
            res["BannerBgBrush"] = BrushFrom("#1A4F46E5");
            res["ScrollThumbBrush"] = BrushFrom("#300F172A");
            res["CarryBadgeBgBrush"] = BrushFrom("#22D97706");
            res["CarryBadgeTextBrush"] = BrushFrom("#B45309");
        }
    }

    private static SolidColorBrush BrushFrom(string hex)
        => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _activateEvent?.Dispose();
            _activateEvent = null;
            _reloadEvent?.Dispose();
            _reloadEvent = null;
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch
        {
            // Ignore cleanup errors
        }
        base.OnExit(e);
    }
}
