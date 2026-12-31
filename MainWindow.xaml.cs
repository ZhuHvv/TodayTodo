using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TodayTodo.Models;
using TodayTodo.Services;

namespace TodayTodo;

public partial class MainWindow : Window
{
    private enum TodoFilter
    {
        All,
        Active,
        Completed
    }

    private const double CollapsedWindowHeight = 76;
    private const double MinWindowWidth = 260;
    private const double MaxWindowWidth = 960;
    private const double MinExpandedHeight = 220;
    private const double MaxExpandedHeight = 1200;

    // Win32 constants for click-through & global hotkey
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_LAYERED = 0x00080000L;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int WM_HOTKEY = 0x0312;
    private const int HOTKEY_ID_CLICKTHROUGH = 0x2001;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_P = 0x50;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private static long GetExStyle(IntPtr hwnd)
        => IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64() : GetWindowLong32(hwnd, GWL_EXSTYLE);

    private static void SetExStyle(IntPtr hwnd, long value)
    {
        if (IntPtr.Size == 8)
            SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(value));
        else
            SetWindowLong32(hwnd, GWL_EXSTYLE, (int)value);
    }

    private readonly TodoStorageService _storage = new();
    private readonly ObservableCollection<TodoItem> _visibleItems = new();
    private readonly DispatcherTimer _midnightTimer;
    private readonly DispatcherTimer _fileReloadDebounceTimer;

    private FileSystemWatcher? _fileWatcher;
    private TodoStoreData _storeData = new();
    private TrayIconService? _trayService;
    private HwndSource? _hwndSource;
    private TodoPriority _newItemPriority = TodoPriority.Medium;
    private TodoFilter _currentFilter = TodoFilter.All;
    private string _editOriginalTitle = string.Empty;
    private double _expandedHeight = 520;
    private bool _isCollapsed;
    private bool _isClickThrough;
    private bool _shownClickThroughHint;
    private bool _hotKeyRegistered;
    private bool _isExiting;
    private bool _isInitializingOpacity;

    public MainWindow()
    {
        InitializeComponent();

        TodoItemsControl.ItemsSource = _visibleItems;

        LoadAndInitialize();

        // Check every minute for midnight date rollover
        _midnightTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(1)
        };
        _midnightTimer.Tick += (_, _) => CheckDateRollover();
        _midnightTimer.Start();

        // Debounce timer for external data.json edits
        _fileReloadDebounceTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        _fileReloadDebounceTimer.Tick += (_, _) =>
        {
            _fileReloadDebounceTimer.Stop();
            ReloadItemsFromDisk();
        };

        StartFileWatcher();

        LocationChanged += (_, _) => SaveWindowBounds();
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        SizeChanged += (_, _) =>
        {
            UpdateProgressBarWidth();
            SaveWindowBounds();
        };
        SourceInitialized += MainWindow_SourceInitialized;
        Closing += MainWindow_Closing;
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        _hotKeyRegistered = RegisterHotKey(hwnd, HOTKEY_ID_CLICKTHROUGH, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_P);
        ApplyClickThroughStyle();
        UpdateClickThroughVisual();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID_CLICKTHROUGH)
        {
            ToggleClickThrough();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void LoadAndInitialize()
    {
        _storeData = _storage.Load();
        var rollover = _storage.CheckAndRollover(_storeData);

        var settings = _storeData.Settings;
        App.ApplyTheme(settings.IsDarkTheme);
        UpdateThemeIcon();

        Topmost = settings.IsTopmost;
        UpdatePinVisual();

        _isClickThrough = settings.IsClickThrough;
        UpdateClickThroughVisual();

        ApplyOpacityPercent((int)Math.Round(Math.Clamp(settings.WindowOpacity, 0.0, 1.0) * 100), save: false);

        Width = Math.Clamp(settings.WindowWidth, MinWindowWidth, MaxWindowWidth);
        _expandedHeight = Math.Clamp(settings.WindowHeight, MinExpandedHeight, MaxExpandedHeight);
        Height = _expandedHeight;

        if (settings.WindowLeft.HasValue && settings.WindowTop.HasValue)
        {
            Left = settings.WindowLeft.Value;
            Top = settings.WindowTop.Value;
            EnsureOnScreen();
        }
        else
        {
            // Default to top-right area of primary screen
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Right - Width - 24;
            Top = workArea.Top + 48;
        }

        _isCollapsed = settings.IsCollapsed;
        ApplyCollapsedState(animateSave: false);

        _trayService = new TrayIconService(Topmost, _isClickThrough);
        _trayService.RestoreRequested += () => Dispatcher.BeginInvoke(RestoreFromBackground);
        _trayService.ToggleTopmostRequested += () => Dispatcher.BeginInvoke(ToggleTopmost);
        _trayService.ToggleClickThroughRequested += () => Dispatcher.BeginInvoke(ToggleClickThrough);
        _trayService.ResetOpacityRequested += () => Dispatcher.BeginInvoke(() =>
        {
            ApplyOpacityPercent(94, save: true);
            RestoreFromBackground();
        });
        _trayService.ExitRequested += () => Dispatcher.BeginInvoke(ExitApplication);

        UpdateDateHeader();
        UpdateNewPriorityVisual();
        RefreshListAndProgress();

        if (rollover.RolledOver && (rollover.ArchivedCount > 0 || rollover.CarriedOverCount > 0))
        {
            ShowRolloverBanner(rollover);
        }
    }

    private void EnsureOnScreen()
    {
        var vLeft = SystemParameters.VirtualScreenLeft;
        var vTop = SystemParameters.VirtualScreenTop;
        var vRight = vLeft + SystemParameters.VirtualScreenWidth;
        var vBottom = vTop + SystemParameters.VirtualScreenHeight;

        if (Left + Width < vLeft + 60 || Left > vRight - 60)
        {
            Left = SystemParameters.WorkArea.Right - Width - 24;
        }
        if (Top < vTop - 10 || Top > vBottom - 60)
        {
            Top = SystemParameters.WorkArea.Top + 48;
        }
    }

    private void CheckDateRollover()
    {
        var rollover = _storage.CheckAndRollover(_storeData);
        UpdateDateHeader();
        if (rollover.RolledOver)
        {
            RefreshListAndProgress();
            if (rollover.ArchivedCount > 0 || rollover.CarriedOverCount > 0)
            {
                ShowRolloverBanner(rollover);
            }
        }
    }

    private void ShowRolloverBanner(RolloverResult rollover)
    {
        var parts = new List<string>();
        if (rollover.ArchivedCount > 0)
            parts.Add($"已归档 {rollover.ArchivedCount} 项已完成");
        if (rollover.CarriedOverCount > 0)
            parts.Add($"结转 {rollover.CarriedOverCount} 项未完成");

        RolloverBannerText.Text = $"新的一天开始：{string.Join("，", parts)}";
        RolloverBanner.Visibility = Visibility.Visible;
    }

    private void UpdateDateHeader()
    {
        var now = DateTime.Now;
        var culture = new CultureInfo("zh-CN");
        var dayOfWeek = now.DayOfWeek switch
        {
            DayOfWeek.Monday => "周一",
            DayOfWeek.Tuesday => "周二",
            DayOfWeek.Wednesday => "周三",
            DayOfWeek.Thursday => "周四",
            DayOfWeek.Friday => "周五",
            DayOfWeek.Saturday => "周六",
            _ => "周日"
        };
        DateSubtitleText.Text = $"{now.ToString("M月d日", culture)} · {dayOfWeek}";
    }

    private void RefreshListAndProgress()
    {
        // Order: incomplete first (by SortOrder, then earliest CreatedAt), then completed
        var ordered = _storeData.Items
            .OrderBy(i => i.IsCompleted)
            .ThenBy(i => i.SortOrder)
            .ThenBy(i => i.CreatedAt)
            .ToList();

        IEnumerable<TodoItem> filtered = _currentFilter switch
        {
            TodoFilter.Active => ordered.Where(i => !i.IsCompleted),
            TodoFilter.Completed => ordered.Where(i => i.IsCompleted),
            _ => ordered
        };

        _visibleItems.Clear();
        foreach (var item in filtered)
        {
            _visibleItems.Add(item);
        }

        var total = _storeData.Items.Count;
        var completed = _storeData.Items.Count(i => i.IsCompleted);

        Title = total == 0 ? "今日待办" : $"今日待办 · {completed}/{total}";
        ProgressPillText.Text = $"{completed}/{total}";
        _trayService?.UpdateProgress(completed, total, force: true);

        ClearCompletedButton.Visibility = completed > 0 ? Visibility.Visible : Visibility.Collapsed;

        EmptyStatePanel.Visibility = _visibleItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateText.Text = _currentFilter switch
        {
            TodoFilter.Active => total == 0 ? "点击右上角 + 添加你的第一条今日待办" : "太棒了！今日待办已全部完成",
            TodoFilter.Completed => "还没有已完成的任务",
            _ => "今天还没有待办，点击右上角 + 快速添加"
        };

        UpdateFilterButtonVisuals();
        UpdateProgressBarWidth();
    }

    private void UpdateProgressBarWidth()
    {
        var total = _storeData.Items.Count;
        var completed = _storeData.Items.Count(i => i.IsCompleted);
        var ratio = total == 0 ? 0.0 : (double)completed / total;

        var trackWidth = Math.Max(0, ActualWidth - 48);
        ProgressBarFill.Width = trackWidth * ratio;
    }

    private void UpdateFilterButtonVisuals()
    {
        var accentBg = (Brush)Application.Current.Resources["AccentSoftBrush"];
        var accentFg = (Brush)Application.Current.Resources["AccentBrush"];
        var secondaryFg = (Brush)Application.Current.Resources["SecondaryTextBrush"];

        void SetStyle(Button btn, bool active)
        {
            btn.Background = active ? accentBg : Brushes.Transparent;
            btn.Foreground = active ? accentFg : secondaryFg;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        SetStyle(FilterAllButton, _currentFilter == TodoFilter.All);
        SetStyle(FilterActiveButton, _currentFilter == TodoFilter.Active);
        SetStyle(FilterCompletedButton, _currentFilter == TodoFilter.Completed);
    }

    private void SaveStore()
    {
        _storeData.Settings.IsTopmost = Topmost;
        _storeData.Settings.IsClickThrough = _isClickThrough;
        _storeData.Settings.WindowOpacity = Opacity;
        _storeData.Settings.IsCollapsed = _isCollapsed;
        _storage.Save(_storeData);
    }

    private void SaveWindowBounds()
    {
        if (WindowState != WindowState.Normal || !IsLoaded) return;

        _storeData.Settings.WindowLeft = Left;
        _storeData.Settings.WindowTop = Top;
        _storeData.Settings.WindowWidth = Width;
        if (!_isCollapsed)
        {
            _expandedHeight = Height;
            _storeData.Settings.WindowHeight = _expandedHeight;
        }
        _storage.Save(_storeData);
    }

    public void RestoreFromBackground()
    {
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        if (_storeData.Settings.IsTopmost)
        {
            // Toggle briefly to ensure Windows Z-order brings it cleanly to top
            Topmost = false;
            Topmost = true;
        }
    }

    private void ToggleTopmost()
    {
        Topmost = !Topmost;
        _storeData.Settings.IsTopmost = Topmost;
        UpdatePinVisual();
        _trayService?.UpdateTopmostState(Topmost);
        SaveStore();
    }

    private void ToggleClickThrough()
    {
        SetClickThrough(!_isClickThrough, save: true, showHint: true);
    }

    private void SetClickThrough(bool enabled, bool save, bool showHint)
    {
        _isClickThrough = enabled;
        _storeData.Settings.IsClickThrough = enabled;

        if (enabled && OpacityPopup.IsOpen)
        {
            OpacityPopup.IsOpen = false;
        }

        ApplyClickThroughStyle();
        UpdateClickThroughVisual();
        _trayService?.UpdateClickThroughState(enabled);

        if (enabled && showHint && !_shownClickThroughHint)
        {
            _shownClickThroughHint = true;
            var hint = _hotKeyRegistered
                ? "点击下层应用不再受阻。按 Ctrl+Alt+P 或在右下角托盘右键菜单可随时关闭。"
                : "点击下层应用不再受阻。请在右下角托盘右键菜单随时关闭。";
            _trayService?.ShowBalloonHint("已开启鼠标穿透", hint);
        }

        if (save)
        {
            SaveStore();
        }
    }

    private void ApplyClickThroughStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        long exStyle = GetExStyle(hwnd);
        if (_isClickThrough)
        {
            exStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT;
        }
        else
        {
            exStyle &= ~WS_EX_TRANSPARENT;
        }

        SetExStyle(hwnd, exStyle);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED | SWP_NOACTIVATE);
    }

    private void UpdateClickThroughVisual()
    {
        var activeBrush = (Brush)Application.Current.Resources["AccentBrush"];
        var mutedBrush = (Brush)Application.Current.Resources["SecondaryTextBrush"];
        var normalBorderBrush = (Brush)Application.Current.Resources["WindowBorderBrush"];

        ClickThroughPointerIcon.Stroke = _isClickThrough ? activeBrush : mutedBrush;
        ClickThroughSlashIcon.Visibility = _isClickThrough ? Visibility.Visible : Visibility.Collapsed;
        ClickThroughBadge.Visibility = _isClickThrough ? Visibility.Visible : Visibility.Collapsed;
        RootCard.BorderBrush = _isClickThrough ? activeBrush : normalBorderBrush;
        ResizeGripVisual.Visibility = (_isCollapsed || _isClickThrough) ? Visibility.Collapsed : Visibility.Visible;

        var hotkeyTip = _hotKeyRegistered ? " · Ctrl+Alt+P" : string.Empty;
        ClickThroughButton.ToolTip = _isClickThrough
            ? $"鼠标穿透（已开启，点击关闭{hotkeyTip}）"
            : $"鼠标穿透（已关闭，点击开启{hotkeyTip}）";
    }

    private void UpdatePinVisual()
    {
        var activeBrush = (Brush)Application.Current.Resources["AccentBrush"];
        var mutedBrush = (Brush)Application.Current.Resources["SecondaryTextBrush"];
        PinIcon.Fill = Topmost ? activeBrush : mutedBrush;
        PinIcon.Opacity = Topmost ? 1.0 : 0.45;
        PinButton.ToolTip = Topmost ? "始终置顶（已开启，点击取消）" : "始终置顶（已关闭，点击开启）";
    }

    private void UpdateThemeIcon()
    {
        ThemeIconText.Text = _storeData.Settings.IsDarkTheme ? "☀" : "☾";
    }

    private void ApplyCollapsedState(bool animateSave = true)
    {
        if (_isCollapsed)
        {
            if (Height > CollapsedWindowHeight + 10)
            {
                _expandedHeight = Height;
            }
            BodyPanel.Visibility = Visibility.Collapsed;
            ResizeGripVisual.Visibility = Visibility.Collapsed;
            ResizeTop.Visibility = Visibility.Collapsed;
            ResizeBottom.Visibility = Visibility.Collapsed;
            ResizeTopLeft.Visibility = Visibility.Collapsed;
            ResizeTopRight.Visibility = Visibility.Collapsed;
            ResizeBottomLeft.Visibility = Visibility.Collapsed;
            ResizeBottomRight.Visibility = Visibility.Collapsed;
            Height = CollapsedWindowHeight;
            CollapseIcon.Data = Geometry.Parse("M 2,3 L 7,8 L 12,3");
            CollapseButton.ToolTip = "展开便签";
        }
        else
        {
            BodyPanel.Visibility = Visibility.Visible;
            ResizeGripVisual.Visibility = _isClickThrough ? Visibility.Collapsed : Visibility.Visible;
            ResizeTop.Visibility = Visibility.Visible;
            ResizeBottom.Visibility = Visibility.Visible;
            ResizeTopLeft.Visibility = Visibility.Visible;
            ResizeTopRight.Visibility = Visibility.Visible;
            ResizeBottomLeft.Visibility = Visibility.Visible;
            ResizeBottomRight.Visibility = Visibility.Visible;
            Height = Math.Max(MinExpandedHeight, _expandedHeight);
            CollapseIcon.Data = Geometry.Parse("M 2,8 L 7,3 L 12,8");
            CollapseButton.ToolTip = "折叠为紧凑标题条";
        }

        if (animateSave)
        {
            SaveStore();
        }
    }

    private void UpdateNewPriorityVisual()
    {
        var (label, hex) = _newItemPriority switch
        {
            TodoPriority.High => ("高", "#FF6B6B"),
            TodoPriority.Medium => ("中", "#F59E0B"),
            _ => ("低", "#60A5FA")
        };
        NewPriorityLabel.Text = label;
        NewPriorityDot.Fill = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
    }

    private void AddNewTodo()
    {
        var text = NewTodoTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        // Append new items to the bottom of incomplete items (earliest at top)
        var incomplete = _storeData.Items.Where(i => !i.IsCompleted).ToList();
        var nextOrder = incomplete.Count == 0 ? 0 : incomplete.Max(i => i.SortOrder) + 1;

        var item = new TodoItem
        {
            Title = text,
            Priority = _newItemPriority,
            CreatedAt = DateTime.Now,
            SortOrder = nextOrder
        };

        _storeData.Items.Add(item);
        NewTodoTextBox.Clear();
        SetQuickAddVisible(false);
        RefreshListAndProgress();
        SaveStore();
    }

    private void SetQuickAddVisible(bool visible)
    {
        if (visible && _isCollapsed)
        {
            _isCollapsed = false;
            ApplyCollapsedState();
        }

        QuickAddBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ToggleAddButton.ToolTip = visible ? "收起添加栏 (Esc)" : "添加待办 (Ctrl+N)";

        if (visible)
        {
            Dispatcher.BeginInvoke(() =>
            {
                NewTodoTextBox.Focus();
                Keyboard.Focus(NewTodoTextBox);
            }, DispatcherPriority.Input);
        }
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SetQuickAddVisible(QuickAddBar.Visibility != Visibility.Visible);
            e.Handled = true;
        }
    }

    private void ToggleAddButton_Click(object sender, RoutedEventArgs e)
    {
        SetQuickAddVisible(QuickAddBar.Visibility != Visibility.Visible);
    }

    private void StartFileWatcher()
    {
        try
        {
            _fileWatcher = new FileSystemWatcher(_storage.DataDirectory, "data.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                EnableRaisingEvents = true
            };
            _fileWatcher.Changed += OnExternalDataFileChanged;
            _fileWatcher.Created += OnExternalDataFileChanged;
            _fileWatcher.Renamed += OnExternalDataFileChanged;
        }
        catch
        {
            // Keep app functional even if watcher fails
        }
    }

    private void OnExternalDataFileChanged(object sender, FileSystemEventArgs e)
    {
        // Ignore events triggered by our own Save()
        if ((DateTime.UtcNow - _storage.LastSelfWriteUtc).TotalMilliseconds < 450)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            _fileReloadDebounceTimer.Stop();
            _fileReloadDebounceTimer.Start();
        });
    }

    public void ReloadItemsFromDisk()
    {
        // Don't interrupt active inline editing
        if (_storeData.Items.Any(i => i.IsEditing))
        {
            return;
        }

        var latest = _storage.Load();
        var rollover = _storage.CheckAndRollover(latest);

        _storeData.LastActiveDate = latest.LastActiveDate;
        _storeData.Items = latest.Items;

        UpdateDateHeader();
        RefreshListAndProgress();

        if (rollover.RolledOver && (rollover.ArchivedCount > 0 || rollover.CarriedOverCount > 0))
        {
            ShowRolloverBanner(rollover);
        }
    }

    public void RequestGracefulExit() => ExitApplication();

    private void CleanupResources()
    {
        _midnightTimer.Stop();
        _fileReloadDebounceTimer.Stop();
        _fileWatcher?.Dispose();
        if (_hwndSource is not null)
        {
            if (_hotKeyRegistered)
            {
                UnregisterHotKey(_hwndSource.Handle, HOTKEY_ID_CLICKTHROUGH);
                _hotKeyRegistered = false;
            }
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }
        _trayService?.Dispose();
    }

    private void ExitApplication()
    {
        _isExiting = true;
        SaveWindowBounds();
        SaveStore();
        CleanupResources();
        Close();
        Application.Current.Shutdown();
    }

    // --- Event Handlers ---

    private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            _isCollapsed = !_isCollapsed;
            ApplyCollapsedState();
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void ClickThroughButton_Click(object sender, RoutedEventArgs e) => ToggleClickThrough();

    private void PinButton_Click(object sender, RoutedEventArgs e) => ToggleTopmost();

    private void CollapseButton_Click(object sender, RoutedEventArgs e)
    {
        _isCollapsed = !_isCollapsed;
        ApplyCollapsedState();
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        _storeData.Settings.IsDarkTheme = !_storeData.Settings.IsDarkTheme;
        App.ApplyTheme(_storeData.Settings.IsDarkTheme);
        UpdateThemeIcon();
        UpdatePinVisual();
        UpdateClickThroughVisual();
        UpdateFilterButtonVisuals();
        SaveStore();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        ExitApplication();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_isExiting)
        {
            SaveWindowBounds();
            SaveStore();
            CleanupResources();
            Application.Current.Shutdown();
        }
    }

    private void DismissBanner_Click(object sender, RoutedEventArgs e)
    {
        RolloverBanner.Visibility = Visibility.Collapsed;
    }

    private void NewPriorityButton_Click(object sender, RoutedEventArgs e)
    {
        _newItemPriority = _newItemPriority switch
        {
            TodoPriority.Medium => TodoPriority.High,
            TodoPriority.High => TodoPriority.Low,
            _ => TodoPriority.Medium
        };
        UpdateNewPriorityVisual();
    }

    private void NewTodoTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        InputPlaceholder.Visibility = string.IsNullOrEmpty(NewTodoTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void NewTodoTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddNewTodo();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            NewTodoTextBox.Clear();
            SetQuickAddVisible(false);
            e.Handled = true;
        }
    }

    private void AddTodoButton_Click(object sender, RoutedEventArgs e) => AddNewTodo();

    private void TodoCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: TodoItem item } cb)
        {
            item.IsCompleted = cb.IsChecked == true;
        }
        RefreshListAndProgress();
        SaveStore();
    }

    private void CycleItemPriority_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TodoItem item })
        {
            item.Priority = item.Priority switch
            {
                TodoPriority.Low => TodoPriority.Medium,
                TodoPriority.Medium => TodoPriority.High,
                _ => TodoPriority.Low
            };
            SaveStore();
        }
    }

    private void TodoTitle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement { DataContext: TodoItem item })
        {
            foreach (var other in _storeData.Items)
            {
                other.IsEditing = false;
            }
            _editOriginalTitle = item.Title;
            item.IsEditing = true;
            e.Handled = true;
        }
    }

    private void EditTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.IsVisible)
        {
            tb.Focus();
            tb.CaretIndex = tb.Text.Length;
            tb.SelectAll();
        }
    }

    private void EditTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: TodoItem item }) return;

        if (e.Key == Key.Enter)
        {
            CommitEdit(item);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            item.Title = _editOriginalTitle;
            item.IsEditing = false;
            e.Handled = true;
        }
    }

    private void EditTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: TodoItem item } && item.IsEditing)
        {
            CommitEdit(item);
        }
    }

    private void CommitEdit(TodoItem item)
    {
        var trimmed = item.Title.Trim();
        item.Title = string.IsNullOrWhiteSpace(trimmed) ? _editOriginalTitle : trimmed;
        item.IsEditing = false;
        SaveStore();
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TodoItem item })
        {
            MoveItem(item, -1);
        }
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TodoItem item })
        {
            MoveItem(item, +1);
        }
    }

    private void MoveItem(TodoItem item, int delta)
    {
        var group = _storeData.Items
            .Where(i => i.IsCompleted == item.IsCompleted)
            .OrderBy(i => i.SortOrder)
            .ToList();

        var index = group.IndexOf(item);
        var targetIndex = index + delta;
        if (index < 0 || targetIndex < 0 || targetIndex >= group.Count) return;

        group.RemoveAt(index);
        group.Insert(targetIndex, item);

        for (int i = 0; i < group.Count; i++)
        {
            group[i].SortOrder = i;
        }

        SaveStore();
        RefreshListAndProgress();
    }

    private void DeleteItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TodoItem item })
        {
            _storeData.Items.Remove(item);
            RefreshListAndProgress();
            SaveStore();
        }
    }

    private void FilterAll_Click(object sender, RoutedEventArgs e)
    {
        _currentFilter = TodoFilter.All;
        RefreshListAndProgress();
    }

    private void FilterActive_Click(object sender, RoutedEventArgs e)
    {
        _currentFilter = TodoFilter.Active;
        RefreshListAndProgress();
    }

    private void FilterCompleted_Click(object sender, RoutedEventArgs e)
    {
        _currentFilter = TodoFilter.Completed;
        RefreshListAndProgress();
    }

    private void ApplyOpacityPercent(int percent, bool save)
    {
        percent = Math.Clamp(percent, 0, 100);
        _isInitializingOpacity = true;
        Opacity = percent / 100.0;
        OpacityButton.Content = $"透明度 {percent}%";
        OpacityPopupValueText.Text = $"{percent}%";
        if ((int)Math.Round(OpacitySlider.Value) != percent)
        {
            OpacitySlider.Value = percent;
        }
        _isInitializingOpacity = false;

        if (save)
        {
            SaveStore();
        }
    }

    private void OpacityButton_Click(object sender, RoutedEventArgs e)
    {
        OpacityPopup.IsOpen = !OpacityPopup.IsOpen;
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingOpacity || !IsLoaded) return;
        ApplyOpacityPercent((int)Math.Round(e.NewValue), save: true);
    }

    private void OpacityButton_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var current = (int)Math.Round(Opacity * 100);
        var step = e.Delta > 0 ? 5 : -5;
        ApplyOpacityPercent(current + step, save: true);
        e.Handled = true;
    }

    private void ClearCompleted_Click(object sender, RoutedEventArgs e)
    {
        _storeData.Items.RemoveAll(i => i.IsCompleted);
        RefreshListAndProgress();
        SaveStore();
    }

    private void ApplyHorizontalLeftResize(double delta)
    {
        var newWidth = Math.Clamp(Width - delta, MinWindowWidth, MaxWindowWidth);
        var actualDelta = Width - newWidth;
        if (Math.Abs(actualDelta) > 0.01)
        {
            Left += actualDelta;
            Width = newWidth;
        }
    }

    private void ApplyHorizontalRightResize(double delta)
    {
        Width = Math.Clamp(Width + delta, MinWindowWidth, MaxWindowWidth);
    }

    private void ApplyVerticalTopResize(double delta)
    {
        if (_isCollapsed) return;
        var newHeight = Math.Clamp(Height - delta, MinExpandedHeight, MaxExpandedHeight);
        var actualDelta = Height - newHeight;
        if (Math.Abs(actualDelta) > 0.01)
        {
            Top += actualDelta;
            Height = newHeight;
            _expandedHeight = newHeight;
        }
    }

    private void ApplyVerticalBottomResize(double delta)
    {
        if (_isCollapsed) return;
        var newHeight = Math.Clamp(Height + delta, MinExpandedHeight, MaxExpandedHeight);
        Height = newHeight;
        _expandedHeight = newHeight;
    }

    private void ResizeLeft_DragDelta(object sender, DragDeltaEventArgs e)
        => ApplyHorizontalLeftResize(e.HorizontalChange);

    private void ResizeRight_DragDelta(object sender, DragDeltaEventArgs e)
        => ApplyHorizontalRightResize(e.HorizontalChange);

    private void ResizeTop_DragDelta(object sender, DragDeltaEventArgs e)
        => ApplyVerticalTopResize(e.VerticalChange);

    private void ResizeBottom_DragDelta(object sender, DragDeltaEventArgs e)
        => ApplyVerticalBottomResize(e.VerticalChange);

    private void ResizeTopLeft_DragDelta(object sender, DragDeltaEventArgs e)
    {
        ApplyHorizontalLeftResize(e.HorizontalChange);
        ApplyVerticalTopResize(e.VerticalChange);
    }

    private void ResizeTopRight_DragDelta(object sender, DragDeltaEventArgs e)
    {
        ApplyHorizontalRightResize(e.HorizontalChange);
        ApplyVerticalTopResize(e.VerticalChange);
    }

    private void ResizeBottomLeft_DragDelta(object sender, DragDeltaEventArgs e)
    {
        ApplyHorizontalLeftResize(e.HorizontalChange);
        ApplyVerticalBottomResize(e.VerticalChange);
    }

    private void ResizeBottomRight_DragDelta(object sender, DragDeltaEventArgs e)
    {
        ApplyHorizontalRightResize(e.HorizontalChange);
        ApplyVerticalBottomResize(e.VerticalChange);
    }
}
