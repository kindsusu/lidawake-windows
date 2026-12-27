using System;
using System.Runtime.InteropServices;
using LidAwake.Core;
using static LidAwake.Native.NativeMethods;

namespace LidAwake.Native
{
    /// <summary>전원 구성표의 '덮개를 닫을 때' 값. 로그인한 사용자는 관리자 권한 없이 바꿀 수 있다.</summary>
    internal sealed class PowerSchemes : ILidSettings
    {
        private static Guid buttons = new Guid("4f971e89-eebd-4455-a8de-9e59040e7347");   // SUB_BUTTONS
        private static Guid lid = new Guid("5ca83367-6e45-459f-a27b-476b1d01c936");       // LIDACTION
        private const int AccessScheme = 16;
        private const uint BlockedByGroupPolicy = 1260;

        public Guid? ActiveScheme()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var pointer) != 0 || pointer == IntPtr.Zero) return null;
            try { return (Guid)Marshal.PtrToStructure(pointer, typeof(Guid)); }
            finally { LocalFree(pointer); }
        }

        public bool SchemeExists(Guid scheme)
        {
            for (uint index = 0; ; index++)
            {
                var buffer = new byte[16];
                var size = (uint)buffer.Length;
                var result = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, buffer, ref size);
                if (result == 259) return false;    // ERROR_NO_MORE_ITEMS: 끝까지 찾아도 없다
                if (result != 0) return true;       // 확인하지 못했으면 있다고 보고 기록을 지우지 않는다
                if (new Guid(buffer) == scheme) return true;
            }
        }

        public uint? Read(Guid scheme, PowerSide side)
        {
            uint value;
            var result = side == PowerSide.AC
                ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref buttons, ref lid, out value)
                : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref buttons, ref lid, out value);
            return result == 0 ? value : (uint?)null;
        }

        public bool Write(Guid scheme, PowerSide side, uint value) => 0 == (side == PowerSide.AC
            ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref buttons, ref lid, value)
            : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref buttons, ref lid, value));

        public bool Apply(Guid scheme) => ActiveScheme() == scheme && PowerSetActiveScheme(IntPtr.Zero, ref scheme) == 0;

        public bool BlockedByPolicy(PowerSide side) => PowerSettingAccessCheck((int)side, ref lid) == BlockedByGroupPolicy;
    }
}
