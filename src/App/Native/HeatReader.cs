using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using static LidAwake.Native.NativeMethods;

namespace LidAwake.Native
{
    /// <summary>
    /// Windows 성능 카운터 'Thermal Zone Information'에서 열 때문에 성능을 낮추는 중인지 읽는다.
    /// 온도 영역이 없는 PC나 읽을 수 없는 PC에서는 null이다. 화면 스레드에서 부르지 않는다.
    /// </summary>
    internal sealed class HeatReader : IDisposable
    {
        private const uint FormatLong = 0x100, MoreData = 0x800007D2;
        private const int ThermalReason = 1;
        private IntPtr query, limits, reasons;

        public bool? Throttled()
        {
            if (query == IntPtr.Zero && !Open()) return null;
            if (PdhCollectQueryData(query) != 0) { Dispose(); return null; }
            var limit = Read(limits);
            var reason = Read(reasons);
            if (limit.Count == 0 || reason.Count == 0) return null;
            foreach (var zone in limit)
                if (zone.Value < 100 && reason.TryGetValue(zone.Key, out var why) && (why & ThermalReason) != 0) return true;
            return false;
        }

        private bool Open()
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { query = IntPtr.Zero; return false; }
            // 한글 Windows는 카운터 이름도 번역되어 있어 영어 이름으로 찾는 함수를 쓴다.
            if (PdhAddEnglishCounter(query, @"\Thermal Zone Information(*)\% Passive Limit", IntPtr.Zero, out limits) == 0
                && PdhAddEnglishCounter(query, @"\Thermal Zone Information(*)\Throttle Reasons", IntPtr.Zero, out reasons) == 0) return true;
            Dispose();
            return false;
        }

        private static Dictionary<string, int> Read(IntPtr counter)
        {
            var result = new Dictionary<string, int>();
            uint size = 0;
            if (PdhGetFormattedCounterArray(counter, FormatLong, ref size, out _, IntPtr.Zero) != MoreData || size == 0) return result;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(counter, FormatLong, ref size, out var count, buffer) != 0) return result;
                for (var i = 0; i < count; i++)
                {
                    // PDH_FMT_COUNTERVALUE_ITEM: 이름 포인터, 8바이트째 상태, 16바이트째 값. 한 칸 24바이트
                    var item = buffer + i * 24;
                    var status = (uint)Marshal.ReadInt32(item, 8);
                    if (status > 1) continue;
                    result[Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? ""] = Marshal.ReadInt32(item, 16);
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return result;
        }

        public void Dispose()
        {
            if (query != IntPtr.Zero) PdhCloseQuery(query);
            query = limits = reasons = IntPtr.Zero;
        }
    }
}
