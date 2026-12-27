using System;
using System.Collections.Generic;
using System.Linq;

namespace LidAwake.Core
{
    public enum NoticeKind { Battery, Heat, Cutoff, Timer, Jobs, Estimate, Unplug, Restore }

    public static class NoticeInfo
    {
        public static readonly NoticeKind[] All = (NoticeKind[])Enum.GetValues(typeof(NoticeKind));
        public static readonly string[] PriorityNames = { "최소", "낮음", "보통", "높음", "긴급" };

        public static string Title(this NoticeKind kind)
        {
            switch (kind)
            {
                case NoticeKind.Battery: return "배터리 잔량";
                case NoticeKind.Heat: return "발열 상승";
                case NoticeKind.Cutoff: return "보호 작동";
                case NoticeKind.Timer: return "타이머 종료 전";
                case NoticeKind.Jobs: return "작업 종료";
                case NoticeKind.Estimate: return "배터리 시간 예측";
                case NoticeKind.Unplug: return "충전기 분리";
                default: return "설정 복구 실패";
            }
        }

        public static bool Urgent(this NoticeKind kind) => kind == NoticeKind.Cutoff || kind == NoticeKind.Restore;

        public static int StandardPriority(this NoticeKind kind) =>
            kind.Urgent() ? 5 : kind == NoticeKind.Jobs || kind == NoticeKind.Estimate ? 3 : 4;
    }

    public sealed class NoticeDelivery
    {
        public NoticeDelivery(bool sound, int priority) { Sound = sound; Priority = priority; }
        public bool Sound { get; }
        public int Priority { get; }
    }

    /// <summary>실제로 보낼 알림 하나. 소리와 휴대폰 전송은 앱이 맡는다.</summary>
    public sealed class NoticeMessage
    {
        public NoticeMessage(NoticeKind kind, string title, string message, string speech, NoticeDelivery delivery)
        {
            Kind = kind; Title = title; Message = message; Speech = speech; Delivery = delivery;
        }
        public NoticeKind Kind { get; }
        public string Title { get; }
        public string Message { get; }
        public string Speech { get; }
        public NoticeDelivery Delivery { get; }
    }

    /// <summary>같은 경고의 반복만 줄인다. 새 타이머와 다른 작업 묶음의 알림은 막지 않는다.</summary>
    public sealed class NoticePolicy
    {
        private static readonly TimeSpan Repeat = TimeSpan.FromMinutes(5);
        private readonly Dictionary<NoticeKind, DateTime> last = new Dictionary<NoticeKind, DateTime>();

        /// <param name="now">UTC</param>
        /// <param name="localHour">야간 무음 판단에 쓰는 현지 시각의 시(0~23)</param>
        public NoticeDelivery? Decide(NoticeKind kind, bool enabled, bool sound, int priority,
                                      bool deduplicate, bool quiet, DateTime now, int localHour)
        {
            if (!enabled) return null;
            var repeats = !kind.Urgent() && kind != NoticeKind.Timer && kind != NoticeKind.Jobs;
            if (deduplicate && repeats && last.TryGetValue(kind, out var at) && now >= at && now - at < Repeat) return null;
            last[kind] = now;
            var muted = quiet && !kind.Urgent() && (localHour >= 22 || localHour < 7);
            var level = priority >= 1 && priority <= 5 ? priority : kind.StandardPriority();
            return new NoticeDelivery(sound && !muted, muted ? 1 : level);
        }
    }

    public sealed class ForecastWarning
    {
        private bool warned;
        public void Reset() => warned = false;

        public bool ShouldSend(int? minutes)
        {
            if (minutes == null) { warned = false; return false; }
            if (minutes > 40) warned = false;
            if (warned || minutes < 1 || minutes > 30) return false;
            return warned = true;
        }
    }

    public static class NtfyTopic
    {
        private const string Letters = "abcdefghijkmnpqrstuvwxyz23456789";

        public static bool Valid(string? topic) => topic != null && topic.Length >= 8 && topic.Length <= 64
            && topic.All(c => c < 128 && (char.IsLetterOrDigit(c) || c == '-' || c == '_'));

        /// <summary>남이 짐작할 수 없는 이름. 난수는 암호용 생성기에서 받는다.</summary>
        public static string Random(Func<int, byte[]> secureBytes)
        {
            // 글자가 32개라 바이트를 32로 나눈 나머지가 고르게 나온다.
            return "lidawake-" + new string(secureBytes(16).Select(b => Letters[b % Letters.Length]).ToArray());
        }
    }
}
