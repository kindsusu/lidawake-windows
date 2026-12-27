using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;

namespace LidAwake.Core
{
    /// <summary>15초마다, 그리고 켜고 끄거나 전원이 바뀔 때 부른다. 앱이 멈춰 있던 구간은 합산하지 않는다. 시각은 모두 UTC로 받는다.</summary>
    public sealed class UsageLog
    {
        public const string FileName = "usage.json";

        [DataContract]
        private sealed class Summary
        {
            [DataMember] public string Day { get; set; } = "";
            [DataMember] public double Seconds { get; set; }
            [DataMember] public int Drain { get; set; }
            [DataMember] public List<string> Entries { get; set; } = new List<string>();
        }

        private struct Sample { public DateTime At; public bool Active, OnAC; public int? Level; }

        private const int Target = SessionPolicy.BatteryLimit, MaxEntries = 50;
        private const string Unmeasured = "배터리 사용 시 측정";
        private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(120);
        private readonly ITextStore store;
        private Summary summary;
        private Sample? previous;
        private readonly List<KeyValuePair<DateTime, int>> trend = new List<KeyValuePair<DateTime, int>>();
        private DateTime lastSave = DateTime.MinValue;

        public UsageLog(ITextStore store, DateTime now)
        {
            this.store = store;
            summary = Json.Read<Summary>(store.Read(FileName)) ?? new Summary { Day = DayOf(now) };
            summary.Entries = summary.Entries ?? new List<string>();
        }

        public int? MinutesToLimit { get; private set; }
        public string Estimate { get; private set; } = Unmeasured;
        public IReadOnlyList<string> History => summary.Entries;

        public string Today
        {
            get
            {
                var minutes = (int)(summary.Seconds / 60);
                var time = minutes == 0 && summary.Seconds > 0 ? "1분 미만" : Duration(minutes);
                return $"유지 {time} · 배터리 {summary.Drain}%p 소모";
            }
        }

        private static string DayOf(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public static string Duration(int minutes) => minutes < 60 ? $"{minutes}분"
            : $"{minutes / 60}시간" + (minutes % 60 == 0 ? "" : $" {minutes % 60}분");

        /// <summary>정해진 동작 이름과 종료 사유만 받는다. 작업 이름·인수·경로는 보관하지 않는다.</summary>
        public void Record(string message, DateTime now)
        {
            var clean = message.Trim();
            if (clean.Length == 0 || clean.Length > 100 || clean.IndexOfAny(new[] { '\r', '\n', '/', '\\' }) >= 0) return;
            summary.Entries.Insert(0, now.ToLocalTime().ToString("MM.dd HH:mm", CultureInfo.InvariantCulture) + "  " + clean);
            if (summary.Entries.Count > MaxEntries) summary.Entries.RemoveRange(MaxEntries, summary.Entries.Count - MaxEntries);
            Save(now);
        }

        public void Clear(DateTime now)
        {
            summary = new Summary { Day = DayOf(now) };
            previous = null;
            trend.Clear();
            lastSave = DateTime.MinValue;
            MinutesToLimit = null;
            Estimate = Unmeasured;
            store.Delete(FileName);
        }

        public void Take(bool active, int? percent, bool onAC, DateTime now)
        {
            var day = DayOf(now);
            var changedDay = day != summary.Day;
            if (changedDay) { summary.Day = day; summary.Seconds = 0; summary.Drain = 0; }
            var current = new Sample { At = now, Active = active, OnAC = onAC, Level = percent >= 0 && percent <= 100 ? percent : null };
            var gap = previous == null ? TimeSpan.Zero : now - previous.Value.At;
            var contiguous = gap >= TimeSpan.Zero && gap <= MaxGap;
            var fresh = previous == null || !contiguous || previous.Value.OnAC != onAC || previous.Value.Active != active;
            if (previous is Sample old && old.Active && contiguous)
            {
                // 끝내는 순간까지의 시간은 이전 상태에 넣는다. 자정 전 배터리 변화량은 추측하지 않는다.
                var midnight = now.ToLocalTime().Date.ToUniversalTime();
                summary.Seconds += (now - (old.At > midnight ? old.At : midnight)).TotalSeconds;
                if (!changedDay && !old.OnAC && !onAC && old.Level > current.Level) summary.Drain += old.Level.Value - current.Level!.Value;
            }
            previous = current;
            if (fresh) trend.Clear();
            Estimate = Forecast(current);
            if (fresh || changedDay || active && now - lastSave >= TimeSpan.FromSeconds(60)) Save(now);
        }

        private string Forecast(Sample sample)
        {
            MinutesToLimit = null;
            if (sample.Level == null || sample.OnAC || !sample.Active)
            {
                trend.Clear();
                return sample.Level == null ? "배터리 정보 없음" : sample.OnAC ? "충전기 연결 중" : "켜면 예상 시간 측정";
            }
            var level = sample.Level.Value;
            if (level <= Target) { MinutesToLimit = 0; return $"배터리 {Target}% 이하"; }
            // 최근 한 시간만 반영한다. 잔량이 늘면 전원 전환이나 배터리 보정으로 보고 새로 잰다.
            if (trend.Count > 0 && level > trend[trend.Count - 1].Value) trend.Clear();
            trend.RemoveAll(t => t.Key < sample.At.AddHours(-1));
            if (trend.Count == 0 || sample.At - trend[trend.Count - 1].Key >= TimeSpan.FromSeconds(30))
                trend.Add(new KeyValuePair<DateTime, int>(sample.At, level));
            var first = trend[0];
            var used = first.Value - level;
            var span = (sample.At - first.Key).TotalSeconds;
            if (span < 300 || used < 2) return $"{Target}%까지 측정 중";
            var minutes = Math.Max(1, (int)Math.Round(span * (level - Target) / used / 60, MidpointRounding.AwayFromZero));
            MinutesToLimit = minutes;
            return $"{Target}%까지 약 {Duration(minutes)}";
        }

        private void Save(DateTime now)
        {
            if (store.Write(FileName, Json.Write(summary))) lastSave = now;
        }
    }
}
