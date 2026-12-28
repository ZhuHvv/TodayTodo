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
    private const string QuitEventName = "Global\\TodayTodo_Quit_Event_v1";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private EventWaitHandle? _reloadEvent;
    private EventWaitHandle? _quitEvent;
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
        _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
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
            if (arg.Equals("--quit", StringComparison.OrdinalIgnoreCase))
            {
                SignalEvent(QuitEventName);
                return true;
            }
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

        var quitThread = new Thread(() =>
        {
            while (_quitEvent is not null)
            {
                try
                {
                    if (_quitEvent.WaitOne())
                    {
                        Dispatcher.BeginInvoke(() => _mainWindow?.RequestGracefulExit());
                        break;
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
            Name = "GracefulQuitListener"
        };
        quitThread.Start();
    }

    public static void ApplyTheme(bool isDark)
    {
        var res = Current.Resources;
        if (isDark)
        {
            res["WindowBgBrush"] = BrushFrom("#EE171522");
            res["WindowBorderBrush"] = BrushFrom("#3EC4B5FD");
            res["HeaderDividerBrush"] = BrushFrom("#1EC4B5FD");
            res["CardBgBrush"] = BrushFrom("#12FFFFFF");
            res["CardHoverBgBrush"] = BrushFrom("#1FFFFFFF");
            res["InputBgBrush"] = BrushFrom("#18FFFFFF");
            res["InputBorderBrush"] = BrushFrom("#33C4B5FD");
            res["PrimaryTextBrush"] = BrushFrom("#F5F3FF");
            res["SecondaryTextBrush"] = BrushFrom("#A59EC0");
            res["AccentBrush"] = BrushFrom("#8B5CF6");
            res["AccentSoftBrush"] = BrushFrom("#338B5CF6");
            res["ProgressTrackBrush"] = BrushFrom("#24C4B5FD");
            res["ProgressFillBrush"] = GradientFrom("#7C3AED", "#C084FC");
            res["BannerBgBrush"] = BrushFrom("#287C3AED");
            res["ScrollThumbBrush"] = BrushFrom("#44C4B5FD");
            res["CarryBadgeBgBrush"] = BrushFrom("#2DF59E0B");
            res["CarryBadgeTextBrush"] = BrushFrom("#FBBF24");
        }
        else
        {
            res["WindowBgBrush"] = BrushFrom("#F6FFFFFF");
            res["WindowBorderBrush"] = BrushFrom("#55C4B5FD");
            res["HeaderDividerBrush"] = BrushFrom("#26A78BFA");
            res["CardBgBrush"] = BrushFrom("#CCF5F3FF");
            res["CardHoverBgBrush"] = BrushFrom("#FFEDE9FE");
            res["InputBgBrush"] = BrushFrom("#E8F5F3FF");
            res["InputBorderBrush"] = BrushFrom("#55C4B5FD");
            res["PrimaryTextBrush"] = BrushFrom("#1E1B2E");
            res["SecondaryTextBrush"] = BrushFrom("#6B6580");
            res["AccentBrush"] = BrushFrom("#6D28D9");
            res["AccentSoftBrush"] = BrushFrom("#227C3AED");
            res["ProgressTrackBrush"] = BrushFrom("#FFDDD6FE");
            res["ProgressFillBrush"] = GradientFrom("#6D28D9", "#A855F7");
            res["BannerBgBrush"] = BrushFrom("#1E7C3AED");
            res["ScrollThumbBrush"] = BrushFrom("#55A78BFA");
            res["CarryBadgeBgBrush"] = BrushFrom("#22D97706");
            res["CarryBadgeTextBrush"] = BrushFrom("#B45309");
        }
    }

    private static SolidColorBrush BrushFrom(string hex)
        => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private static LinearGradientBrush GradientFrom(string startHex, string endHex)
        => new(
            (Color)ColorConverter.ConvertFromString(startHex)!,
            (Color)ColorConverter.ConvertFromString(endHex)!,
            new Point(0, 0),
            new Point(1, 0));

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _activateEvent?.Dispose();
            _activateEvent = null;
            _reloadEvent?.Dispose();
            _reloadEvent = null;
            _quitEvent?.Dispose();
            _quitEvent = null;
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
