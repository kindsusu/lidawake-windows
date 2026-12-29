using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace LidAwake.Core
{
    /// <summary>전원 공급 상태. Windows는 덮개 동작 값을 충전기(AC)와 배터리(DC)에 따로 둔다.</summary>
    public enum PowerSide { AC = 0, DC = 1 }

    /// <summary>덮개를 닫았을 때 Windows가 하는 동작(LIDACTION 값).</summary>
    public static class LidAction
    {
        public const uint DoNothing = 0, Sleep = 1, Hibernate = 2, ShutDown = 3;
    }

    public enum LidPosition { Unknown, Open, Closed }

    public enum SleepCause
    {
        /// <summary>배터리·발열 보호. 다른 앱의 요청이 있어도 잠재운다.</summary>
        Safety,
        /// <summary>타이머·작업·자동 켜기 종료. 다른 앱이 유지를 요청 중이면 잠재우지 않는다.</summary>
        Ended,
        /// <summary>'충전기 연결 중에만' 상태에서 충전기가 빠짐.</summary>
        Unplugged
    }

    /// <summary>잠재우기 직전에 다시 읽은 상태. 예약할 때 본 값을 그대로 믿지 않는다.</summary>
    public struct SleepCheck
    {
        public long Scheduled, Current;
        public bool Active, External, Remote;
        public LidPosition Lid;
        public LidEffect Effect;
        /// <summary>예약하게 만든 이유가 지금도 남아 있는가.</summary>
        public bool CauseStillApplies;
    }

    public static class SessionPolicy
    {
        public const int BatteryLimit = 20;
        public const int BatteryWarning = BatteryLimit + 5;
        public static readonly string LowBattery = $"배터리 {BatteryLimit}% 미만";
        public static readonly int[] Durations = { 15, 30, 60, 120, 240, 480 };

        public static string? Cutoff(bool low, bool hot, bool guardBattery, bool guardHeat)
        {
            if (guardHeat && hot) return "발열";
            if (guardBattery && low) return LowBattery;
            return null;
        }

        /// <summary>
        /// 덮개가 닫혀 있고, 외부 화면·원격 접속이 없고, 덮개 동작이 원래대로 돌아온 것이 확인됐을 때만 허용한다.
        /// 하나라도 확인할 수 없으면 잠재우지 않는다.
        /// </summary>
        public static bool SleepAllowed(SleepCause cause, SleepCheck now) =>
            now.Scheduled == now.Current
            && now.Active == (cause == SleepCause.Unplugged)
            && now.Lid == LidPosition.Closed
            && !now.External && !now.Remote
            && now.Effect == LidEffect.Normal
            && now.CauseStillApplies;

        public static DateTime? Extended(DateTime? deadline, int minutes, DateTime now)
        {
            if (deadline == null || deadline <= now || (minutes != 15 && minutes != 30)) return null;
            return deadline.Value.AddMinutes(minutes);
        }
    }

    [DataContract]
    public sealed class AwakeProfile : IEquatable<AwakeProfile>
    {
        [DataMember] public bool Lid { get; set; }
        [DataMember] public bool OnlyAC { get; set; }
        [DataMember] public bool Display { get; set; }
        [DataMember] public bool Auto { get; set; }
        [DataMember] public bool Smart { get; set; }

        public static readonly string[] Names = { "개발", "다운로드", "회의", "외출" };

        public static AwakeProfile? Default(string name)
        {
            switch (name)
            {
                case "개발": return new AwakeProfile { Lid = true, Auto = true };
                case "다운로드": return new AwakeProfile { Lid = true, OnlyAC = true, Auto = true };
                case "회의": return new AwakeProfile { Display = true };
                case "외출": return new AwakeProfile { Lid = true, OnlyAC = true };
                default: return null;
            }
        }

        public string Summary => string.Join(" · ",
            !Lid ? "덮개 열 때만" : OnlyAC ? "충전 중 덮개 유지" : "덮개 유지",
            Display ? "화면 유지" : "화면 꺼짐 허용",
            Auto ? (Smart ? "AI 활동 감지" : "자동 켜기") : "자동 켜기 안 함");

        public bool Equals(AwakeProfile? other) => other != null && Lid == other.Lid && OnlyAC == other.OnlyAC
            && Display == other.Display && Auto == other.Auto && Smart == other.Smart;
        public override bool Equals(object? obj) => Equals(obj as AwakeProfile);
        public override int GetHashCode() =>
            (Lid ? 1 : 0) | (OnlyAC ? 2 : 0) | (Display ? 4 : 0) | (Auto ? 8 : 0) | (Smart ? 16 : 0);
    }

    public enum HeatLevel { Unsupported, Normal, Warm, Hot }

    /// <summary>
    /// Windows에는 맥의 thermalState 같은 단계 값이 없다. 온도 영역(Thermal Zone)이 열 때문에 성능을 낮추고 있는지만 읽는다.
    /// 처음 관찰되면 '따뜻함', 2분 동안 이어지면 '뜨거움'으로 본다. 읽을 수 없으면 '지원 안 됨'이다.
    /// </summary>
    public sealed class HeatTracker
    {
        public static readonly TimeSpan HotAfter = TimeSpan.FromMinutes(2);
        /// <summary>측정이 이만큼 끊기면(절전 등) 이어진 것으로 보지 않는다.</summary>
        private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(60);
        private DateTime? since, last;

        public HeatLevel Level { get; private set; } = HeatLevel.Unsupported;

        /// <param name="throttled">열로 성능을 낮추는 중인지. 읽지 못했으면 null</param>
        public HeatLevel Feed(bool? throttled, DateTime now)
        {
            if (throttled == null) { since = last = null; return Level = HeatLevel.Unsupported; }
            if (throttled == false) { since = last = null; return Level = HeatLevel.Normal; }
            var gap = last == null ? TimeSpan.Zero : now - last.Value;
            if (since == null || gap < TimeSpan.Zero || gap > MaxGap) since = now;
            last = now;
            return Level = now - since.Value >= HotAfter ? HeatLevel.Hot : HeatLevel.Warm;
        }
    }
}
