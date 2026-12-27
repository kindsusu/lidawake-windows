using System;
using System.Linq;
using LidAwake.Core;
using Xunit;

namespace LidAwake.CoreTests
{
    public class UsageTests
    {
        private static readonly DateTime Day = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Local);
        private static readonly DateTime Noon = Day.AddHours(12).ToUniversalTime();

        [Fact]
        public void 오늘의_합계와_배터리_예상_시간()
        {
            var store = new MemoryStore();
            var log = new UsageLog(store, Noon);
            void Take(int seconds, int? percent, bool ac = false, bool active = true) => log.Take(active, percent, ac, Noon.AddSeconds(seconds));

            Take(0, 80, true); Assert.Null(log.MinutesToLimit);
            Take(60, 85, true); Assert.Contains("충전기", log.Estimate);
            Take(120, 85); Take(180, 84); Take(240, 84); Take(300, 84); Take(360, 83);
            Assert.Contains("측정 중", log.Estimate);
            Take(420, 82);
            Assert.Equal(103, log.MinutesToLimit);
            Assert.Equal("20%까지 약 1시간 43분", log.Estimate);
            Assert.Equal("유지 7분 · 배터리 3%p 소모", log.Today);
            Take(480, 81, active: false); Assert.Null(log.MinutesToLimit);
            Take(540, 70, active: false);
            Assert.Equal("유지 8분 · 배터리 4%p 소모", log.Today); Assert.Contains("켜면", log.Estimate);
            Take(600, 70); Assert.Contains("측정 중", log.Estimate);
            Take(660, 99, true); Take(720, 75);
            Assert.Equal("유지 10분 · 배터리 4%p 소모", log.Today);
            Take(780, null); Assert.Contains("정보 없음", log.Estimate);
            Take(840, 20); Assert.Equal(0, log.MinutesToLimit); Assert.Contains("이하", log.Estimate);
            Take(900, 111); Assert.Null(log.MinutesToLimit); Assert.Contains("정보 없음", log.Estimate);
            Take(960, 40); Take(4000, 35);
            Assert.Null(log.MinutesToLimit); Assert.Equal("유지 14분 · 배터리 4%p 소모", log.Today);
            Take(3900, 34);
            Assert.Equal("유지 14분 · 배터리 4%p 소모", log.Today); Assert.Contains("측정 중", log.Estimate);

            log.Record("타이머 종료", Noon); log.Record("/sensitive/path", Noon); log.Record(@"C:\sensitive", Noon); log.Record("예시\n명령", Noon);
            Assert.Contains("12:00", Assert.Single(log.History));

            var again = new UsageLog(store, Noon);
            Assert.Equal(log.History, again.History); Assert.Equal(log.Today, again.Today);
            again.Take(true, 30, false, Noon.AddSeconds(4000));
            Assert.Equal(log.Today, again.Today); Assert.Contains("측정 중", again.Estimate);
        }

        [Fact]
        public void 자정이_지나면_새로_센다()
        {
            var midnight = Day.AddDays(1).ToUniversalTime();
            var log = new UsageLog(new MemoryStore(), midnight.AddMinutes(-5));
            log.Take(true, 30, false, midnight.AddSeconds(-45));
            log.Take(true, 29, false, midnight.AddSeconds(15));
            Assert.Equal("유지 1분 미만 · 배터리 0%p 소모", log.Today);
            log.Take(false, 28, false, midnight.AddSeconds(60));
            Assert.Equal("유지 1분 · 배터리 1%p 소모", log.Today);
        }

        [Fact]
        public void 기록은_50개까지이고_지우면_파일도_없앤다()
        {
            var store = new MemoryStore();
            var log = new UsageLog(store, Noon);
            for (var i = 1; i <= 55; i++) log.Record($"시험 {i}", Noon);
            Assert.Equal(50, log.History.Count);
            Assert.EndsWith("시험 55", log.History[0]); Assert.EndsWith("시험 6", log.History.Last());
            log.Clear(Noon);
            Assert.Empty(store.Files); Assert.Empty(log.History); Assert.Contains("유지 0분", log.Today);
        }

        [Fact]
        public void 예상_시간은_최근_소모량으로_계산한다()
        {
            var log = new UsageLog(new MemoryStore(), Noon);
            for (var minute = 0; minute <= 5; minute++) log.Take(true, 34 - Math.Min(minute, 2), false, Noon.AddMinutes(minute));
            Assert.Equal(30, log.MinutesToLimit); Assert.Equal("20%까지 약 30분", log.Estimate);
            log.Take(true, 31, false, Noon.AddSeconds(360)); Assert.Equal(22, log.MinutesToLimit);
            log.Take(true, 31, true, Noon.AddSeconds(361)); Assert.Null(log.MinutesToLimit);
            log.Take(true, 19, false, Noon.AddSeconds(362)); Assert.Equal(0, log.MinutesToLimit);
        }

        [Fact]
        public void 손상된_사용_기록은_새로_시작한다()
        {
            var store = new MemoryStore { Files = { [UsageLog.FileName] = "{\"Seconds\": \"엉뚱한 값\"" } };
            Assert.Contains("유지 0분", new UsageLog(store, Noon).Today);
        }
    }

    public class StoreTests
    {
        [Fact]
        public void 처음_실행의_기본값()
        {
            var s = new Settings();
            Assert.True(s.LidMode && s.BatteryGuard && s.HeatGuard && s.ShowTime && s.AutoMode && s.WarnEnabled && s.SoundEnabled && s.Deduplicate);
            Assert.False(s.OnlyOnAC || s.KeepDisplay || s.Smart || s.Travel || s.Hotkeys || s.Quiet || s.Introduced);
            Assert.Equal("", s.NtfyTopic);
            Assert.Equal(new[] { "claude", "codex", "gemini", "downloads" }, s.Triggers.Select(t => t.Id));
            Assert.All(s.Triggers, t => Assert.True(t.Enabled && t.BuiltIn));
        }

        [Fact]
        public void 저장하고_다시_읽으면_같다()
        {
            var s = new Settings { LidMode = false, OnlyOnAC = true, HeatGuard = false, NtfyTopic = "예시-topic", LastProfile = "회의", Travel = true };
            s.Notice(NoticeKind.Battery).Priority = 2;
            s.Notice(NoticeKind.Heat).Sound = false;
            s.Profiles["외출"] = new AwakeProfile { Display = true, Smart = true };
            s.Triggers[1].Enabled = false;
            s.Triggers.Add(Trigger.ForApp("obs64.exe", "OBS"));
            var copy = Json.Read<Settings>(Json.Write(s))!;
            Assert.False(copy.LidMode); Assert.True(copy.OnlyOnAC); Assert.False(copy.HeatGuard); Assert.True(copy.Travel); Assert.True(copy.BatteryGuard);
            Assert.Equal("예시-topic", copy.NtfyTopic);
            Assert.Equal(2, copy.Notice(NoticeKind.Battery).Priority); Assert.False(copy.Notice(NoticeKind.Heat).Sound); Assert.True(copy.Notice(NoticeKind.Heat).Enabled);
            Assert.Equal(s.Profiles["외출"], copy.Profile("외출")); Assert.Equal(AwakeProfile.Default("개발"), copy.Profile("개발")); Assert.Null(copy.Profile("없음"));
            Assert.Equal(s.Triggers.Select(t => t.Id), copy.Triggers.Select(t => t.Id));
            Assert.False(copy.Triggers[1].Enabled);
            Assert.Equal(new[] { "obs64" }, copy.Triggers.Last().ProcessNames);
        }

        [Fact]
        public void 옛_파일에_없는_항목은_기본값으로_채운다()
        {
            var s = Json.Read<Settings>("{\"Introduced\":true,\"Triggers\":[{\"Id\":\"claude\",\"Name\":\"Claude\",\"Enabled\":false}]}")!;
            Assert.True(s.Introduced && s.LidMode && s.BatteryGuard && s.WarnEnabled);
            Assert.False(s.Triggers[0].Enabled);
            Assert.Equal(new[] { "claude", "codex", "gemini", "downloads" }, s.Triggers.Select(t => t.Id));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("{")]
        [InlineData("{\"LidMode\":\"아니오\"}")]
        [InlineData("깨진 파일")]
        public void 손상된_파일은_null로_알린다(string? text) => Assert.Null(Json.Read<Settings>(text));

        [Fact]
        public void 덮개_기록을_저장하고_다시_읽는다()
        {
            var record = new LidRecord { Scheme = Guid.NewGuid(), Side = PowerSide.DC, Original = 2 };
            var copy = Json.Read<LidRecord>(Json.Write(record))!;
            Assert.Equal(record.Scheme, copy.Scheme); Assert.Equal(PowerSide.DC, copy.Side); Assert.Equal(2u, copy.Original); Assert.True(copy.Valid);
        }
    }
}
