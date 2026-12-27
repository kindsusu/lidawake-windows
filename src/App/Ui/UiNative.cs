using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LidAwake.Ui
{
    /// <summary>창을 실제 픽셀로 놓을 때 쓰는 Windows 호출. 모니터마다 배율이 달라도 자리가 어긋나지 않는다.</summary>
    internal static class UiNative
    {
#pragma warning disable 0649 // Windows가 채우는 값
        [StructLayout(LayoutKind.Sequential)]
        internal struct Point { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Rect
        {
            public int Left, Top, Right, Bottom;
            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
#pragma warning restore 0649

        internal enum Edge { None, Left, Top, Right, Bottom }

        /// <summary>모니터 하나. 좌표는 픽셀, Scale은 1.0 = 100%</summary>
        internal sealed class Screen
        {
            public Screen(IntPtr handle, Rect work, Edge taskbar, double scale) { Handle = handle; Work = work; Taskbar = taskbar; Scale = scale; }
            public IntPtr Handle { get; }
            public Rect Work { get; }
            /// <summary>작업 표시줄이 붙은 변. 자동 숨김이면 None</summary>
            public Edge Taskbar { get; }
            public double Scale { get; }
        }

        private const uint DefaultToPrimary = 1, DefaultToNearest = 2;
        private const uint NoSize = 0x0001, NoZOrder = 0x0004, NoActivate = 0x0010;
        private const int ExStyle = -20, ToolWindow = 0x00000080;

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point point, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);

        internal static Screen Primary() => Describe(MonitorFromPoint(new Point(), DefaultToPrimary));

        /// <summary>그 자리의 가운데가 있는 모니터</summary>
        internal static Screen At(Rect area) =>
            Describe(MonitorFromPoint(new Point { X = (area.Left + area.Right) / 2, Y = (area.Top + area.Bottom) / 2 }, DefaultToNearest));

        private static Screen Describe(IntPtr handle)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(handle, ref info))
            {
                // 화면 잠금·원격 연결 전환 순간에는 모니터 정보를 읽지 못할 수 있다.
                var area = SystemParameters.WorkArea;
                info.Work = new Rect { Left = (int)area.Left, Top = (int)area.Top, Right = (int)area.Right, Bottom = (int)area.Bottom };
                return new Screen(handle, info.Work, Edge.Bottom, 1);
            }
            var edge = info.Work.Bottom < info.Monitor.Bottom ? Edge.Bottom
                : info.Work.Top > info.Monitor.Top ? Edge.Top
                : info.Work.Left > info.Monitor.Left ? Edge.Left
                : info.Work.Right < info.Monitor.Right ? Edge.Right : Edge.None;
            var scale = GetDpiForMonitor(handle, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1;
            return new Screen(handle, info.Work, edge, scale);
        }

        /// <summary>
        /// 창을 그 모니터로 옮긴다. 배율은 창이 있는 모니터를 따르므로 크기를 계산하기 전에 먼저 옮겨야 한다.
        /// </summary>
        internal static void BringTo(IntPtr window, Screen screen)
        {
            if (MonitorFromWindow(window, DefaultToNearest) != screen.Handle) Move(window, screen.Work.Left, screen.Work.Top);
        }

        /// <summary>WPF가 이 창에 실제로 쓰는 배율</summary>
        internal static double Scale(IntPtr window, double fallback)
        {
            var target = HwndSource.FromHwnd(window)?.CompositionTarget;
            return target == null ? fallback : target.TransformToDevice.M11;
        }

        internal static void Move(IntPtr window, int x, int y) =>
            SetWindowPos(window, IntPtr.Zero, x, y, 0, 0, NoSize | NoZOrder | NoActivate);

        internal static void MoveToCursor(IntPtr window)
        {
            if (GetCursorPos(out var point)) Move(window, point.X, point.Y);
        }

        /// <summary>Alt+Tab 목록에 나오지 않게 한다.</summary>
        internal static void HideFromSwitcher(IntPtr window) => SetWindowLong(window, ExStyle, GetWindowLong(window, ExStyle) | ToolWindow);

        internal static void Front(Window window)
        {
            window.Activate();
            var handle = new WindowInteropHelper(window).Handle;
            if (handle != IntPtr.Zero) SetForegroundWindow(handle);
        }

        /// <summary>지금 앞에 있는 창이 다른 프로그램의 것인가. 창이 바뀌는 중이라 알 수 없으면 false</summary>
        internal static bool AnotherAppInFront()
        {
            var window = GetForegroundWindow();
            if (window == IntPtr.Zero) return false;
            GetWindowThreadProcessId(window, out var process);
            using (var me = Process.GetCurrentProcess()) return process != (uint)me.Id;
        }
    }

    /// <summary>열려 있는 메뉴와 대화상자의 수. 패널이 그 사이에 스스로 닫히지 않게 한다.</summary>
    internal static class Surfaces
    {
        private static int count;
        public static bool Busy => count > 0;
        /// <summary>마지막 메뉴나 대화상자가 닫혔다.</summary>
        public static event Action? Emptied;

        public static void Begin() => count++;

        public static void End()
        {
            if (count > 0) count--;
            if (count == 0) Emptied?.Invoke();
        }
    }
}
