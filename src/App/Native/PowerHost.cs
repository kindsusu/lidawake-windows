using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using LidAwake.Core;
using static LidAwake.Native.NativeMethods;

namespace LidAwake.Native
{
    internal sealed class PowerHost : IPowerHost, IDisposable
    {
        private readonly Func<IntPtr> window;
        private IntPtr request = InvalidHandle;
        private bool display, stale;

        /// <param name="window">화면을 끌 때 메시지를 받을 숨은 창</param>
        public PowerHost(Func<IntPtr> window)
        {
            this.window = window;
            var caps = new byte[76];
            if (CallNtPowerInformation(4, IntPtr.Zero, 0, caps, (uint)caps.Length) != 0) return;
            HasLid = caps[2] != 0;          // LidPresent
            HiberFile = caps[8] != 0;       // HiberFilePresent
            ModernStandby = caps[20] != 0;  // AoAc
        }

        public bool HasLid { get; }
        public bool ModernStandby { get; }
        private bool HiberFile { get; }

        /// <summary>Windows가 알려 준 덮개 상태. 덮개가 없으면 알림이 오지 않아 Unknown으로 남는다.</summary>
        public LidPosition LidState { get; set; } = LidPosition.Unknown;
        public LidPosition Lid() => LidState;

        public BatteryState? Battery()
        {
            if (!GetSystemPowerStatus(out var status) || (status.BatteryFlag & 128) != 0 && status.BatteryFlag != 255) return null;
            // 충전기 상태를 모르면 배터리로 본다. 그래야 보호가 빠지지 않는다.
            return new BatteryState { Percent = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : (int?)null, OnAC = status.ACLineStatus == 1 };
        }

        public bool HasExternalDisplay()
        {
            const uint activeOnly = 2;
            if (GetDisplayConfigBufferSizes(activeOnly, out var paths, out var modes) != 0) return true;
            var pathInfo = new byte[Math.Max(1, paths) * 72];
            var modeInfo = new byte[Math.Max(1, modes) * 64];
            if (paths == 0) return false;
            if (QueryDisplayConfig(activeOnly, ref paths, pathInfo, ref modes, modeInfo, IntPtr.Zero) != 0) return true;
            for (var i = 0; i < paths; i++)
            {
                // DISPLAYCONFIG_PATH_INFO: 원본 20바이트 뒤 대상 정보의 16바이트째가 연결 방식이다.
                switch (BitConverter.ToUInt32(pathInfo, i * 72 + 36))
                {
                    case 0x80000000: case 6: case 11: case 13: break;   // INTERNAL, LVDS, DISPLAYPORT_EMBEDDED, UDI_EMBEDDED
                    default: return true;
                }
            }
            return false;
        }

        public bool IsRemoteSession() => GetSystemMetrics(0x1000) != 0;

        private static IntPtr Create()
        {
            var text = Marshal.StringToHGlobalUni("깨어있기: 작업이 끝날 때까지 잠자기 방지");
            try
            {
                var context = new ReasonContext { Version = 0, Flags = SimpleString, Reason = text };
                return PowerCreateRequest(ref context);
            }
            finally { Marshal.FreeHGlobal(text); }
        }

        private static void Close(IntPtr handle) { if (handle != InvalidHandle && handle != IntPtr.Zero) CloseHandle(handle); }

        public bool Hold(bool wantDisplay)
        {
            if (request != InvalidHandle && !stale)
            {
                if (wantDisplay == display) return true;
                if (!(wantDisplay ? PowerSetRequest(request, RequestDisplay) : PowerClearRequest(request, RequestDisplay))) return false;
                display = wantDisplay;
                return true;
            }
            // 새 요청을 먼저 잡고 옛 요청을 놓아 사이가 비지 않게 한다.
            var fresh = Create();
            if (fresh == InvalidHandle || fresh == IntPtr.Zero) return false;
            if (!PowerSetRequest(fresh, RequestSystem) || wantDisplay && !PowerSetRequest(fresh, RequestDisplay)) { Close(fresh); return false; }
            Close(request);
            request = fresh;
            display = wantDisplay;
            stale = false;
            return true;
        }

        /// <summary>절전을 거치면 Windows가 요청을 끝낸다. 다음 Hold에서 새로 요청한다.</summary>
        public void Invalidate() => stale = request != InvalidHandle;

        public void Release()
        {
            Close(request);
            request = InvalidHandle;
            display = stale = false;
        }

        public void Pulse(bool wantDisplay)
        {
            SetThreadExecutionState(SystemRequired | (wantDisplay ? DisplayRequired : 0));
            // 모던 스탠바이는 배터리에서 오래된 요청을 끝내므로 주기적으로 새로 요청한다.
            if (ModernStandby && Battery()?.OnAC == false) { stale = true; Hold(wantDisplay); }
        }

        public bool? Holding()
        {
            var state = new byte[4];
            if (CallNtPowerInformation(16, IntPtr.Zero, 0, state, 4) != 0) return null;
            return (BitConverter.ToUInt32(state, 0) & (SystemRequired | DisplayRequired)) != 0;
        }

        public void Sleep(uint action)
        {
            if (action == LidAction.Hibernate && HiberFile) { Task.Run(() => Suspend(true)); return; }
            if (!ModernStandby) { Task.Run(() => Suspend(false)); return; }
            // 모던 스탠바이에는 S1~S3이 없어 SetSuspendState로 재울 수 없다. 화면을 끄면 Windows가 대기로 넘어간다.
            const uint sysCommand = 0x112;
            DefWindowProc(window(), sysCommand, new IntPtr(0xF170), new IntPtr(2));
        }

        private static void Suspend(bool hibernate)
        {
            const uint adjust = 0x20, query = 0x8;
            using (var self = Process.GetCurrentProcess())
            {
                if (!OpenProcessToken(self.Handle, adjust | query, out var token)) return;
                try
                {
                    if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out var luid)) return;
                    var state = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 };
                    AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero);
                }
                finally { CloseHandle(token); }
            }
            if (!SetSuspendState(hibernate, false, false)) Log.Write("절전 요청 실패", new Win32Exception());
        }

        public void Dispose() => Release();
    }
}
