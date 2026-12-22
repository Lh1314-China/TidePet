using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using TidePet.Native;

namespace TidePet.UI;

/// <summary>
/// 桌宠 / 托盘右键菜单。独立于 WS_EX_NOACTIVATE 的宠物窗：普通可激活 WPF 窗口 + 真实按钮项，
/// 不走原生 TrackPopupMenu（原生菜单挂在 NOACTIVATE 顶层窗上时 SetForegroundWindow 可能失败，表现为一闪而过 / 点不中）。
/// </summary>
internal sealed class PetMenuWindow : Window
{
    private static readonly SolidColorBrush HoverBrush = new(Color.FromRgb(0x1C, 0x4A, 0x4B));
    private bool _closing;
    private bool _hasActivated;
    private bool _prevAnyMouseDown;
    private readonly DispatcherTimer _outsideTimer;

    internal TrayManager.TrayCommand Command { get; private set; } = TrayManager.TrayCommand.None;

    internal PetMenuWindow(bool clickThrough)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowActivated = true;
        Focusable = true;
        Opacity = 0d;

        StackPanel panel = new() { Margin = new Thickness(4), MinWidth = 152 };
        AddItem(panel, "互动一下", TrayManager.TrayCommand.Interact);
        AddItem(panel, "暂停·隐藏", TrayManager.TrayCommand.TogglePause);
        AddItem(panel, "调头", TrayManager.TrayCommand.TurnAround);
        AddItem(panel, "随机换位置", TrayManager.TrayCommand.RandomRelocate);
        panel.Children.Add(CreateSeparator());
        AddItem(panel, clickThrough ? "✓ 完全穿透" : "完全穿透", TrayManager.TrayCommand.ToggleClickThrough);
        AddItem(panel, "设置", TrayManager.TrayCommand.OpenSettings);
        panel.Children.Add(CreateSeparator());
        AddItem(panel, "退出", TrayManager.TrayCommand.Exit);

        Border root = new()
        {
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x2B, 0x31)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3D, 0x7B, 0x76)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(4),
            Child = panel,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.38, Color = Colors.Black },
        };
        Content = root;

        Loaded += OnLoaded;
        Activated += (_, _) => _hasActivated = true;
        Deactivated += OnDeactivated;
        PreviewKeyDown += OnPreviewKeyDown;

        // 不依赖窗口激活的兜底：即使前台锁导致菜单没抢到焦点，点到窗口外也会关闭。
        _outsideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _outsideTimer.Tick += OnOutsideTimerTick;
        Closed += (_, _) => _outsideTimer.Stop();
    }

    private void AddItem(Panel panel, string text, TrayManager.TrayCommand command)
    {
        Border item = new()
        {
            Padding = new Thickness(12, 8, 16, 8),
            CornerRadius = new CornerRadius(7),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Focusable = true,
            Child = new TextBlock
            {
                Text = text,
                Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xF8, 0xF4)),
                FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        item.MouseEnter += (_, _) => item.Background = HoverBrush;
        item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
        item.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Choose(command);
        };
        item.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space)
            {
                e.Handled = true;
                Choose(command);
            }
        };
        panel.Children.Add(item);
    }

    private static Border CreateSeparator() => new()
    {
        Height = 1,
        Margin = new Thickness(6, 4, 6, 4),
        Background = new SolidColorBrush(Color.FromArgb(0x55, 0x8F, 0xC7, 0xBF)),
    };

    private void Choose(TrayManager.TrayCommand command)
    {
        Command = command;
        _closing = true;
        Close();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _closing = true;
            Close();
        }
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        if (_hasActivated && !_closing)
        {
            _closing = true;
            Close();
        }
    }

    private void OnOutsideTimerTick(object? sender, EventArgs e)
    {
        if (_closing)
        {
            return;
        }

        // 低位 0x0001 表示“自上次调用以来按下过”，能捕获两次 80ms 轮询之间的极快点击。
        bool anyDown = (Win32Api.GetAsyncKeyState(0x01) & 0x8001) != 0 || (Win32Api.GetAsyncKeyState(0x02) & 0x8001) != 0;
        if (anyDown && !_prevAnyMouseDown && !IsCursorInsideWindow())
        {
            _closing = true;
            Close();
            return;
        }

        _prevAnyMouseDown = anyDown;
    }

    private bool IsCursorInsideWindow()
    {
        if (!Win32Api.GetCursorPos(out Win32Api.Point cursor))
        {
            return false;
        }

        if (!Win32Api.GetWindowRect(new WindowInteropHelper(this).Handle, out Win32Api.Rect rect))
        {
            return false;
        }

        return cursor.X >= rect.Left && cursor.X <= rect.Right && cursor.Y >= rect.Top && cursor.Y <= rect.Bottom;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateLayout();
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Win32Api.GetCursorPos(out Win32Api.Point cursor))
        {
            Opacity = 1d;
            _ = Activate();
            _outsideTimer.Start();
            return;
        }

        if (Win32Api.GetWindowRect(hwnd, out Win32Api.Rect current))
        {
            int width = Math.Max(1, current.Right - current.Left);
            int height = Math.Max(1, current.Bottom - current.Top);
            IntPtr monitor = Win32Api.MonitorFromPoint(cursor, Win32Api.MonitorDefaultToNearest);
            Win32Api.MonitorInfo info = new() { CbSize = Marshal.SizeOf<Win32Api.MonitorInfo>() };
            if (Win32Api.GetMonitorInfo(monitor, ref info) && info.Work.Right > info.Work.Left && info.Work.Bottom > info.Work.Top)
            {
                int x = Math.Clamp(cursor.X, info.Work.Left, Math.Max(info.Work.Left, info.Work.Right - width));
                int y = Math.Clamp(cursor.Y, info.Work.Top, Math.Max(info.Work.Top, info.Work.Bottom - height));
                _ = Win32Api.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Win32Api.SwpNoSize | Win32Api.SwpNoZOrder | Win32Api.SwpNoActivate);
            }
        }

        Opacity = 1d;
        _ = TrayApi.SetForegroundWindow(hwnd);
        _ = Win32Api.PostMessage(hwnd, 0x0000, IntPtr.Zero, IntPtr.Zero);
        _ = Activate();
        _ = Focus();
        _prevAnyMouseDown = (Win32Api.GetAsyncKeyState(0x01) & 0x8000) != 0 || (Win32Api.GetAsyncKeyState(0x02) & 0x8000) != 0;
        _outsideTimer.Start();
    }
}
