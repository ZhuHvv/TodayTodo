using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TodayTodo.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private Icon _icon;
    private readonly ToolStripMenuItem _topmostMenuItem;
    private int _lastCompleted = -1;
    private int _lastTotal = -1;
    private bool _disposed;

    public event Action? RestoreRequested;
    public event Action? ToggleTopmostRequested;
    public event Action? ResetOpacityRequested;
    public event Action? ExitRequested;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public TrayIconService(bool initialTopmost)
    {
        _icon = CreateTrayIcon(0, 0);

        var menu = new ContextMenuStrip();
        var showItem = new ToolStripMenuItem("显示今日待办");
        showItem.Click += (_, _) => RestoreRequested?.Invoke();

        _topmostMenuItem = new ToolStripMenuItem("始终置顶")
        {
            Checked = initialTopmost
        };
        _topmostMenuItem.Click += (_, _) => ToggleTopmostRequested?.Invoke();

        var resetOpacityItem = new ToolStripMenuItem("重置透明度 (94%)");
        resetOpacityItem.Click += (_, _) => ResetOpacityRequested?.Invoke();

        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(showItem);
        menu.Items.Add(_topmostMenuItem);
        menu.Items.Add(resetOpacityItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = "今日待办 (TodayTodo)",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                RestoreRequested?.Invoke();
            }
        };
        _notifyIcon.DoubleClick += (_, _) => RestoreRequested?.Invoke();
    }

    public void UpdateTopmostState(bool isTopmost)
    {
        _topmostMenuItem.Checked = isTopmost;
    }

    public void UpdateProgress(int completedCount, int totalCount)
    {
        if (_disposed) return;

        var remaining = Math.Max(0, totalCount - completedCount);
        var percent = totalCount == 0 ? 0 : (int)Math.Round(completedCount * 100.0 / totalCount);

        var text = totalCount == 0
            ? "今日待办 · 暂无任务"
            : $"今日待办 · 已完成 {completedCount}/{totalCount} ({percent}%) · 剩余 {remaining}";
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;

        if (_lastCompleted != completedCount || _lastTotal != totalCount)
        {
            _lastCompleted = completedCount;
            _lastTotal = totalCount;

            var newIcon = CreateTrayIcon(completedCount, totalCount);
            var oldIcon = _icon;
            _icon = newIcon;
            _notifyIcon.Icon = _icon;
            oldIcon.Dispose();
        }
    }

    private static Icon CreateTrayIcon(int completedCount, int totalCount)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            bool allDone = totalCount > 0 && completedCount >= totalCount;
            var bgStart = allDone ? Color.FromArgb(255, 16, 185, 129) : Color.FromArgb(255, 30, 34, 53);
            var bgEnd = allDone ? Color.FromArgb(255, 5, 150, 105) : Color.FromArgb(255, 45, 50, 78);

            using var bgBrush = new LinearGradientBrush(new Rectangle(1, 1, 30, 30), bgStart, bgEnd, 45f);
            using var path = CreateRoundedRect(new Rectangle(1, 1, 30, 30), 8);
            g.FillPath(bgBrush, path);

            if (totalCount == 0 || allDone)
            {
                using var pen = new Pen(Color.White, 3.2f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawLines(pen, new[]
                {
                    new PointF(9.5f, 16.5f),
                    new PointF(14.0f, 21.0f),
                    new PointF(22.5f, 11.5f)
                });
            }
            else
            {
                // Draw subtle track ring
                var ringRect = new RectangleF(4.5f, 4.5f, 23f, 23f);
                using var trackPen = new Pen(Color.FromArgb(75, 255, 255, 255), 3.0f);
                g.DrawEllipse(trackPen, ringRect);

                // Draw progress arc
                float sweep = (float)(completedCount * 360.0 / totalCount);
                if (sweep > 0.5f)
                {
                    using var arcPen = new Pen(Color.FromArgb(255, 56, 189, 248), 3.0f)
                    {
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round
                    };
                    g.DrawArc(arcPen, ringRect, -90f, sweep);
                }

                // Draw remaining count in center
                var remaining = Math.Max(0, totalCount - completedCount);
                var label = remaining > 99 ? "99" : remaining.ToString();
                var fontSize = label.Length > 1 ? 9.5f : 11.5f;
                using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
                using var sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center
                };
                g.DrawString(label, font, Brushes.White, new RectangleF(0, 0.5f, 32, 32), sf);
            }
        }

        var hIcon = bmp.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2;
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }
}
