using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using static LidAwake.Native.NativeMethods;

namespace LidAwake
{
    /// <summary>보이지 않는 창. Windows의 덮개·전원·로그아웃·단축키 알림을 받는다.</summary>
    internal sealed class MessageWindow : IDisposable
    {
        private static Guid lidSwitch = new Guid("BA3E0F4D-B817-4094-A2D1-D56379E6A0F3");
        private static Guid powerSource = new Guid("5D3E9A59-E9D5-4B00-A6BD-FF34FF516548");
        private static Guid batteryLevel = new Guid("A7AD8041-B45A-4CAE-87A3-EECBB468A9E1");
        private static Guid schemePersonality = new Guid("245D8541-3943-4422-B025-13A784F679B7");
        private const int KeyPower = 1, KeyExtend = 2;

        private readonly HwndSource source;
        private readonly List<IntPtr> registrations = new List<IntPtr>();

        public MessageWindow()
        {
            source = new HwndSource(new HwndSourceParameters("LidAwake") { WindowStyle = 0, ExtendedWindowStyle = 0x80, Width = 0, Height = 0 });
            source.AddHook(Receive);
            foreach (var setting in new[] { lidSwitch, powerSource, batteryLevel, schemePersonality })
            {
                var id = setting;
                var handle = RegisterPowerSettingNotification(source.Handle, ref id, 0);
                if (handle != IntPtr.Zero) registrations.Add(handle);
            }
        }

        public IntPtr Handle => source.Handle;

        /// <summary>true면 닫힘. 등록 직후에도 현재 상태가 한 번 온다.</summary>
        public event Action<bool>? Lid;
        public event Action? Power;
        public event Action? Resumed;
        /// <summary>로그아웃·종료가 확정됐다. 돌아가기 전에 설정을 되돌려야 한다.</summary>
        public event Action? SessionEnding;
        public event Action? CloseRequested;
        public event Action? LookChanged;
        public event Action<string>? HotKey;

        /// <summary>두 단축키 중 하나라도 충돌하면 모두 해제한다.</summary>
        public bool RegisterKeys()
        {
            const uint altControlShift = 1 | 2 | 4, noRepeat = 0x4000;
            UnregisterKeys();
            if (RegisterHotKey(source.Handle, KeyPower, altControlShift | noRepeat, 'K') && RegisterHotKey(source.Handle, KeyExtend, altControlShift | noRepeat, 'E')) return true;
            UnregisterKeys();
            return false;
        }

        public void UnregisterKeys() { UnregisterHotKey(source.Handle, KeyPower); UnregisterHotKey(source.Handle, KeyExtend); }

        internal static string? KeyAction(int id) => id == KeyPower ? "power" : id == KeyExtend ? "extend:30" : null;

        private IntPtr Receive(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            switch (message)
            {
                case 0x218:     // WM_POWERBROADCAST
                    var kind = wParam.ToInt64();
                    if (kind == 0x8013 && lParam != IntPtr.Zero)    // PBT_POWERSETTINGCHANGE
                    {
                        var setting = (Guid)Marshal.PtrToStructure(lParam, typeof(Guid));
                        if (setting == lidSwitch) Lid?.Invoke(Marshal.ReadInt32(lParam, 20) == 0); else Power?.Invoke();
                    }
                    else if (kind == 0x12) Resumed?.Invoke();       // PBT_APMRESUMEAUTOMATIC
                    handled = true;
                    return new IntPtr(1);
                case 0x11:      // WM_QUERYENDSESSION
                    handled = true;
                    return new IntPtr(1);
                case 0x16:      // WM_ENDSESSION
                    if (wParam != IntPtr.Zero) SessionEnding?.Invoke();
                    handled = true;
                    break;
                case 0x10:      // WM_CLOSE: taskkill 같은 정상 종료 요청
                    CloseRequested?.Invoke();
                    handled = true;
                    break;
                case 0x312:     // WM_HOTKEY
                    if (KeyAction(wParam.ToInt32()) is string action) HotKey?.Invoke(action);
                    handled = true;
                    break;
                case 0x1A: case 0x7E: case 0x31A:   // WM_SETTINGCHANGE, WM_DISPLAYCHANGE, WM_THEMECHANGED
                    LookChanged?.Invoke();
                    break;
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            UnregisterKeys();
            foreach (var handle in registrations) UnregisterPowerSettingNotification(handle);
            registrations.Clear();
            source.Dispose();
        }
    }
}
