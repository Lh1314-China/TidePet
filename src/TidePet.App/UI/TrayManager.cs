using System;
using System.Runtime.InteropServices;
using TidePet.Native;

namespace TidePet.UI;

/// <summary>托盘图标与右键菜单（方案 §F1）：Shell_NotifyIconW + 原生弹出菜单，图标由代码绘制。</summary>
internal sealed class TrayManager : IDisposable
{
    /// <summary>菜单命令（菜单项 id 与枚举值一一对应）。</summary>
    internal enum TrayCommand
    {
        None = 0,
        Interact = 1,
        TogglePause = 2,
        ToggleHidden = 3,
        TurnAround = 4,
        RandomRelocate = 5,
        ToggleClickThrough = 6,
        OpenSettings = 7,
        Exit = 8,
    }

    private const uint IconUid = 1;

    private const int IconSize = 32;

    /// <summary>托盘图标的独立回调消息，不能与窗口自身的 WM_RBUTTONUP 混用。</summary>
    internal const int TrayCallbackMessage = 0x8000 + 1;

    private readonly IntPtr _ownerHwnd;

    private TrayApi.NotifyIconData _data;

    private IntPtr _icon;

    private bool _added;

    internal TrayManager(IntPtr ownerHwnd)
    {
        _ownerHwnd = ownerHwnd;
    }

    /// <summary>注册托盘图标（图标为代码绘制的占位团子，不依赖任何素材文件）。</summary>
    internal void Attach(string tooltip)
    {
        if (_added || _ownerHwnd == IntPtr.Zero)
        {
            return;
        }

        _icon = CreateIconFromPixels(IconSize, BuildIconPixels(IconSize));
        if (_icon == IntPtr.Zero)
        {
            return;
        }

        _data = new TrayApi.NotifyIconData
        {
            Hwnd = _ownerHwnd,
            Uid = IconUid,
            Flags = TrayApi.NifMessage | TrayApi.NifIcon | TrayApi.NifTip,
            CallbackMessage = TrayCallbackMessage,
            HIcon = _icon,
            Tip = tooltip,
        };

        _added = TrayApi.Shell_NotifyIcon(TrayApi.NimAdd, ref _data);
    }

    /// <summary>更新托盘悬浮提示。</summary>
    internal void UpdateTooltip(string tooltip)
    {
        if (!_added)
        {
            return;
        }

        _data.Tip = tooltip;
        _ = TrayApi.Shell_NotifyIcon(TrayApi.NimModify, ref _data);
    }

    /// <summary>弹出右键菜单并返回用户选择（无选择返回 None）。</summary>
    internal TrayCommand ShowMenu(bool clickThrough)
    {
        IntPtr menu = TrayApi.CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return TrayCommand.None;
        }

        try
        {
            Append(menu, TrayCommand.Interact, "互动一下");
            Append(menu, TrayCommand.TogglePause, "暂停·隐藏");
            Append(menu, TrayCommand.TurnAround, "调头");
            Append(menu, TrayCommand.RandomRelocate, "随机换位置");
            _ = TrayApi.AppendMenu(menu, TrayApi.MfSeparator, IntPtr.Zero, null);
            Append(menu, TrayCommand.ToggleClickThrough, "完全穿透", checkable: true, checkedNow: clickThrough);
            Append(menu, TrayCommand.OpenSettings, "设置");
            _ = TrayApi.AppendMenu(menu, TrayApi.MfSeparator, IntPtr.Zero, null);
            Append(menu, TrayCommand.Exit, "退出");

            if (!Win32Api.GetCursorPos(out Win32Api.Point cursor))
            {
                return TrayCommand.None;
            }

            // 托盘菜单需要先把自己设为前台窗口，否则点击别处不会收起菜单。
            _ = TrayApi.SetForegroundWindow(_ownerHwnd);
            _ = Win32Api.PostMessage(_ownerHwnd, 0x0000, IntPtr.Zero, IntPtr.Zero);
            int command = TrayApi.TrackPopupMenu(
                menu,
                TrayApi.TpmRightButton | TrayApi.TpmReturnCmd,
                cursor.X,
                cursor.Y,
                0,
                _ownerHwnd,
                IntPtr.Zero);

            return command is > 0 and <= (int)TrayCommand.Exit ? (TrayCommand)command : TrayCommand.None;
        }
        finally
        {
            _ = TrayApi.DestroyMenu(menu);
            // 菜单关闭后补发一条空消息，避免下一次点击被菜单模态循环吞掉（KB135788）。
            _ = Win32Api.PostMessage(_ownerHwnd, 0x0000, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public void Dispose()
    {
        if (_added)
        {
            _ = TrayApi.Shell_NotifyIcon(TrayApi.NimDelete, ref _data);
            _added = false;
        }

        if (_icon != IntPtr.Zero)
        {
            _ = TrayApi.DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }
    }

    private static void Append(IntPtr menu, TrayCommand command, string text, bool checkable = false, bool checkedNow = false)
    {
        uint flags = TrayApi.MfString;
        if (checkable && checkedNow)
        {
            flags |= TrayApi.MfChecked;
        }

        _ = TrayApi.AppendMenu(menu, flags, new IntPtr((int)command), text);
    }

    /// <summary>绘制 32×32 团子图标（樱粉圆身 + 深色眼点，预乘 BGRA，自顶向下）。</summary>
    private static byte[] BuildIconPixels(int size)
    {
        byte[] pixels = new byte[size * size * 4];
        double center = size / 2d;
        double radius = size * 0.42d;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double dx = x + 0.5d - center;
                double dy = y + 0.5d - center;
                double distance = Math.Sqrt((dx * dx) + (dy * dy));
                double alpha = Math.Clamp(radius - distance + 0.5d, 0d, 1d);
                byte a = (byte)Math.Round(alpha * 255d);

                byte r = 0xFF;
                byte g = 0x7A;
                byte b = 0xA2;

                if (IsEyePixel(dx, dy, size))
                {
                    r = 0x1B;
                    g = 0x1B;
                    b = 0x1F;
                }

                int index = ((y * size) + x) * 4;
                pixels[index] = (byte)(b * a / 255);
                pixels[index + 1] = (byte)(g * a / 255);
                pixels[index + 2] = (byte)(r * a / 255);
                pixels[index + 3] = a;
            }
        }

        return pixels;
    }

    private static bool IsEyePixel(double dx, double dy, int size)
    {
        double offset = size * 0.16d;
        double eyeY = -size * 0.10d;
        double eyeRadius = size * 0.075d;

        return EyeHit(dx - offset, dy - eyeY, eyeRadius) || EyeHit(dx + offset, dy - eyeY, eyeRadius);
    }

    private static bool EyeHit(double dx, double dy, double radius) =>
        Math.Sqrt((dx * dx) + (dy * dy)) <= radius;

    private static IntPtr CreateIconFromPixels(int size, byte[] bgra)
    {
        IntPtr hdc = TrayApi.GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        IntPtr colorBitmap = IntPtr.Zero;
        IntPtr maskBitmap = IntPtr.Zero;

        try
        {
            TrayApi.BitmapInfo info = new()
            {
                Header = new TrayApi.BitmapInfoHeader
                {
                    Size = 40,
                    Width = size,
                    Height = -size,
                    Planes = 1,
                    BitCount = 32,
                    Compression = 0,
                    SizeImage = (uint)(size * size * 4),
                },
            };

            colorBitmap = TrayApi.CreateDIBSection(hdc, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (colorBitmap == IntPtr.Zero || bits == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            Marshal.Copy(bgra, 0, bits, bgra.Length);

            maskBitmap = TrayApi.CreateBitmap(size, size, 1, 1, IntPtr.Zero);
            if (maskBitmap == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            TrayApi.IconInfo iconInfo = new()
            {
                IsIcon = true,
                ColorBitmap = colorBitmap,
                MaskBitmap = maskBitmap,
            };

            return TrayApi.CreateIconIndirect(ref iconInfo);
        }
        finally
        {
            if (colorBitmap != IntPtr.Zero)
            {
                _ = TrayApi.DeleteObject(colorBitmap);
            }

            if (maskBitmap != IntPtr.Zero)
            {
                _ = TrayApi.DeleteObject(maskBitmap);
            }

            _ = TrayApi.ReleaseDC(IntPtr.Zero, hdc);
        }
    }
}
