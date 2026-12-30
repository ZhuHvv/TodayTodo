using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace TodayTodo.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private Icon _icon;
    private Icon? _previousIcon;
    private readonly ToolStripMenuItem _progressMenuItem;
    private readonly ToolStripMenuItem _topmostMenuItem;
    private readonly ToolStripMenuItem _clickThroughMenuItem;
    private int _lastCompleted = -1;
    private int _lastTotal = -1;
    private bool _disposed;

    public event Action? RestoreRequested;
    public event Action? ToggleTopmostRequested;
    public event Action? ToggleClickThroughRequested;
    public event Action? ResetOpacityRequested;
    public event Action? ExitRequested;

    public TrayIconService(bool initialTopmost, bool initialClickThrough)
    {
        _icon = CreateTrayIcon(0, 0);

        var menu = new ContextMenuStrip();

        _progressMenuItem = new ToolStripMenuItem("今日进度：0/0")
        {
            Enabled = false
        };

        var showItem = new ToolStripMenuItem("显示今日待办");
        showItem.Click += (_, _) => RestoreRequested?.Invoke();

        _topmostMenuItem = new ToolStripMenuItem("始终置顶")
        {
            Checked = initialTopmost
        };
        _topmostMenuItem.Click += (_, _) => ToggleTopmostRequested?.Invoke();

        _clickThroughMenuItem = new ToolStripMenuItem("鼠标穿透 (Ctrl+Alt+P)")
        {
            Checked = initialClickThrough
        };
        _clickThroughMenuItem.Click += (_, _) => ToggleClickThroughRequested?.Invoke();

        var resetOpacityItem = new ToolStripMenuItem("重置透明度 (94%)");
        resetOpacityItem.Click += (_, _) => ResetOpacityRequested?.Invoke();

        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        menu.Items.Add(_progressMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(showItem);
        menu.Items.Add(_topmostMenuItem);
        menu.Items.Add(_clickThroughMenuItem);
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

    public void UpdateClickThroughState(bool isClickThrough)
    {
        _clickThroughMenuItem.Checked = isClickThrough;
    }

    public void ShowBalloonHint(string title, string message)
    {
        if (_disposed) return;
        _notifyIcon.ShowBalloonTip(2500, title, message, ToolTipIcon.Info);
    }

    public void UpdateProgress(int completedCount, int totalCount, bool force = false)
    {
        if (_disposed) return;

        var remaining = Math.Max(0, totalCount - completedCount);
        var percent = totalCount == 0 ? 0 : (int)Math.Round(completedCount * 100.0 / totalCount);

        _progressMenuItem.Text = totalCount == 0
            ? "今日进度：暂无任务"
            : $"今日进度：{completedCount}/{totalCount} ({percent}%) · 剩余 {remaining}";

        var text = totalCount == 0
            ? "今日待办 · 暂无任务"
            : $"今日待办 · 已完成 {completedCount}/{totalCount} ({percent}%) · 剩余 {remaining}";
        var safeText = text.Length > 63 ? text[..63] : text;

        if (force || _lastCompleted != completedCount || _lastTotal != totalCount)
        {
            _lastCompleted = completedCount;
            _lastTotal = totalCount;

            var newIcon = CreateTrayIcon(completedCount, totalCount);
            // Keep one generation alive until next update so Explorer's async tray renderer never reads a freed HICON
            _previousIcon?.Dispose();
            _previousIcon = _icon;
            _icon = newIcon;
            _notifyIcon.Icon = _icon;
        }

        _notifyIcon.Text = safeText;
    }

    private static Icon CreateTrayIcon(int completedCount, int totalCount)
    {
        // Render once at high-res (192x192) using pure vector paths (no GDI pixel grid-fitting),
        // then bicubic-downsample into all native Windows tray DPI sizes so Explorer never nearest-neighbor scales it.
        const int masterSize = 192;
        using var masterBmp = new Bitmap(masterSize, masterSize, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(masterBmp))
        {
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            bool hasTasks = totalCount > 0;
            int remaining = Math.Max(0, totalCount - completedCount);
            bool allDone = hasTasks && remaining == 0;

            // Clean white rounded square with subtle lavender tint & soft purple border
            var cardRect = new RectangleF(6f, 6f, masterSize - 12f, masterSize - 12f);
            using var bgBrush = new LinearGradientBrush(
                cardRect,
                Color.FromArgb(255, 255, 255, 255),
                Color.FromArgb(255, 245, 243, 255),
                45f);
            using var cardPath = CreateRoundedRectF(cardRect, 40f);
            g.FillPath(bgBrush, cardPath);

            using var borderPen = new Pen(Color.FromArgb(255, 196, 181, 253), 6f);
            g.DrawPath(borderPen, cardPath);

            var purpleMain = Color.FromArgb(255, 109, 40, 217);  // #6D28D9
            var purpleFill = Color.FromArgb(255, 124, 58, 237);  // #7C3AED
            var purpleTrack = Color.FromArgb(255, 221, 214, 254); // #DDD6FE

            if (!hasTasks || allDone)
            {
                // Silky vector purple checkmark
                using var checkPen = new Pen(purpleMain, 22f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawLines(checkPen, new[]
                {
                    new PointF(50f, 98f),
                    new PointF(82f, 130f),
                    new PointF(144f, 62f)
                });
            }
            else
            {
                // Vector glyph path (AddString) avoids GDI pixel grid-fitting completely
                var label = remaining > 99 ? "99" : remaining.ToString();
                float emSize = label.Length == 1 ? 132f : 104f;

                using var textPath = new GraphicsPath();
                using var family = new FontFamily("Segoe UI");
                using var sf = new StringFormat(StringFormat.GenericTypographic);
                textPath.AddString(label, family, (int)FontStyle.Bold, emSize, PointF.Empty, sf);

                // Measure true vector bounds and center precisely above the progress bar
                var bounds = textPath.GetBounds();
                const float areaTop = 18f;
                const float areaHeight = 134f;
                float offsetX = (masterSize - bounds.Width) / 2f - bounds.X;
                float offsetY = areaTop + (areaHeight - bounds.Height) / 2f - bounds.Y;

                using var matrix = new Matrix();
                matrix.Translate(offsetX, offsetY);
                textPath.Transform(matrix);

                using var textBrush = new SolidBrush(purpleMain);
                g.FillPath(textBrush, textPath);

                // Slim bottom purple progress bar
                const float barX = 28f;
                const float barY = 160f;
                const float barW = 136f;
                const float barH = 14f;

                using var trackPath = CreateRoundedRectF(new RectangleF(barX, barY, barW, barH), 7f);
                using var trackBrush = new SolidBrush(purpleTrack);
                g.FillPath(trackBrush, trackPath);

                float ratio = Math.Clamp((float)completedCount / totalCount, 0f, 1f);
                float fillW = barW * ratio;
                if (fillW >= 10f)
                {
                    using var fillPath = CreateRoundedRectF(new RectangleF(barX, barY, fillW, barH), 7f);
                    using var fillBrush = new SolidBrush(purpleFill);
                    g.FillPath(fillBrush, fillPath);
                }
            }
        }

        // Pack native multi-resolution PNG-in-ICO frames (100%, 125%, 150%, 200%, 300% DPI)
        int[] targetSizes = [16, 20, 24, 32, 48];
        var frames = new List<(int Size, byte[] PngBytes)>(targetSizes.Length);

        foreach (int targetSize in targetSizes)
        {
            using var resized = new Bitmap(targetSize, targetSize, PixelFormat.Format32bppArgb);
            using (var rg = Graphics.FromImage(resized))
            {
                rg.SmoothingMode = SmoothingMode.HighQuality;
                rg.CompositingQuality = CompositingQuality.HighQuality;
                rg.InterpolationMode = InterpolationMode.HighQualityBicubic;
                rg.PixelOffsetMode = PixelOffsetMode.HighQuality;
                rg.Clear(Color.Transparent);
                rg.DrawImage(masterBmp, new Rectangle(0, 0, targetSize, targetSize), new Rectangle(0, 0, masterSize, masterSize), GraphicsUnit.Pixel);
            }

            using var pngMs = new MemoryStream();
            resized.Save(pngMs, ImageFormat.Png);
            frames.Add((targetSize, pngMs.ToArray()));
        }

        using var icoStream = new MemoryStream();
        using (var bw = new BinaryWriter(icoStream, System.Text.Encoding.Default, leaveOpen: true))
        {
            // ICONDIR header
            bw.Write((short)0);                 // reserved
            bw.Write((short)1);                 // type = 1 (icon)
            bw.Write((short)frames.Count);      // count

            int offset = 6 + (16 * frames.Count);
            foreach (var (s, pngBytes) in frames)
            {
                bw.Write((byte)s);              // width
                bw.Write((byte)s);              // height
                bw.Write((byte)0);              // color palette
                bw.Write((byte)0);              // reserved
                bw.Write((short)1);             // color planes
                bw.Write((short)32);            // bits per pixel
                bw.Write(pngBytes.Length);      // image data size
                bw.Write(offset);               // offset to PNG data
                offset += pngBytes.Length;
            }

            foreach (var (_, pngBytes) in frames)
            {
                bw.Write(pngBytes);
            }
        }

        icoStream.Position = 0;
        // Request the exact system small-icon size so WinForms NotifyIcon hands Explorer the native DPI frame
        var desiredSize = SystemInformation.SmallIconSize;
        return new Icon(icoStream, desiredSize);
    }

    private static GraphicsPath CreateRoundedRectF(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2f;
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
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
        _previousIcon?.Dispose();
    }
}
