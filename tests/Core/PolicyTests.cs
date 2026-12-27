using System;
using System.Collections.Generic;
using System.Linq;
using LidAwake.Core;
using Xunit;

namespace LidAwake.CoreTests
{
    public class PolicyTests
    {
        private static readonly DateTime Now = new DateTime(2026, 6, 15, 3, 0, 0, DateTimeKind.Utc);
        private static readonly bool[] Flags = { false, true };

        [Fact]
        public void 보호_조건_열여섯_가지_조합()
        {
            foreach (var low in Flags) foreach (var hot in Flags) foreach (var battery in Flags) foreach (var heat in Flags)
                Assert.Equal(low && battery || hot && heat, SessionPolicy.Cutoff(low, hot, battery, heat) != null);
        }

        [Fact]
        public void 잠재우기는_모든_조건이_맞을_때만_한다()
        {
            var allowed = 0;
            foreach (SleepCause cause in Enum.GetValues(typeof(SleepCause)))
            foreach (var same in Flags) foreach (var active in Flags) foreach (LidPosition lid in Enum.GetValues(typeof(LidPosition)))
            foreach (var external in Flags) foreach (var remote in Flags) foreach (LidEffect effect in Enum.GetValues(typeof(LidEffect)))
            foreach (var applies in Flags)
            {
                var ok = SessionPolicy.SleepAllowed(cause, new SleepCheck { Scheduled = 1, Current = same ? 1 : 2, Active = active, Lid = lid,
                    External = external, Remote = remote, Effect = effect, CauseStillApplies = applies });
                var expected = same && active == (cause == SleepCause.Unplugged) && lid == LidPosition.Closed && !external && !remote
                    && effect == LidEffect.Normal && applies;
                Assert.Equal(expected, ok);
                if (ok) allowed++;
            }
            Assert.Equal(3, allowed);
        }

        [Fact]
        public void 연장은_남은_타이머에_15분이나_30분만()
        {
            var end = Now.AddSeconds(350);
            Assert.Equal(end.AddMinutes(30), SessionPolicy.Extended(end, 30, Now));
            Assert.Equal(end.AddMinutes(15), SessionPolicy.Extended(end, 15, Now));
            Assert.Null(SessionPolicy.Extended(end, 20, Now));
            Assert.Null(SessionPolicy.Extended(Now, 30, Now));
            Assert.Null(SessionPolicy.Extended(null, 30, Now));
        }

        [Fact]
        public void 발열은_2분_이어지면_뜨거움이고_읽지_못하면_지원_안_됨()
        {
            var heat = new HeatTracker();
            Assert.Equal(HeatLevel.Unsupported, heat.Level);
            Assert.Equal(HeatLevel.Normal, heat.Feed(false, Now));
            Assert.Equal(HeatLevel.Warm, heat.Feed(true, Now.AddSeconds(15)));
            Assert.Equal(HeatLevel.Warm, heat.Feed(true, Now.AddSeconds(60)));
            Assert.Equal(HeatLevel.Warm, heat.Feed(true, Now.AddSeconds(120)));
            Assert.Equal(HeatLevel.Hot, heat.Feed(true, Now.AddSeconds(135)));
            Assert.Equal(HeatLevel.Normal, heat.Feed(false, Now.AddSeconds(150)));
            Assert.Equal(HeatLevel.Unsupported, heat.Feed(null, Now.AddSeconds(165)));
        }

        [Fact]
        public void 측정이_끊기면_이어진_발열로_보지_않는다()
        {
            var heat = new HeatTracker();
            heat.Feed(true, Now);
            Assert.Equal(HeatLevel.Warm, heat.Feed(true, Now.AddMinutes(30)));
            Assert.Equal(HeatLevel.Warm, heat.Feed(true, Now));
        }

        [Fact]
        public void 야간_무음과_긴급_알림과_중복_방지()
        {
            var policy = new NoticePolicy();
            NoticeDelivery? Check(NoticeKind kind, double seconds = 0, bool on = true, int hour = 23, int priority = 0) =>
                policy.Decide(kind, on, true, priority, true, true, Now.AddSeconds(seconds), hour);

            Assert.Null(Check(NoticeKind.Battery, on: false));
            var quiet = Check(NoticeKind.Battery)!;
            Assert.False(quiet.Sound); Assert.Equal(1, quiet.Priority);
            Assert.Null(Check(NoticeKind.Battery, 299));
            Assert.NotNull(Check(NoticeKind.Battery, 300));
            var urgent = Check(NoticeKind.Cutoff)!;
            Assert.True(urgent.Sound); Assert.Equal(5, urgent.Priority);
            Assert.True(Check(NoticeKind.Restore)!.Sound); Assert.NotNull(Check(NoticeKind.Restore));
            Assert.NotNull(Check(NoticeKind.Timer)); Assert.NotNull(Check(NoticeKind.Timer));
            Assert.NotNull(Check(NoticeKind.Jobs)); Assert.NotNull(Check(NoticeKind.Jobs));
            Assert.Equal(4, Check(NoticeKind.Unplug, hour: 7)!.Priority);
            Assert.Equal(2, Check(NoticeKind.Heat, hour: 21, priority: 2)!.Priority);
            Assert.Equal(1, Check(NoticeKind.Estimate, hour: 6)!.Priority);
        }

        [Fact]
        public void 배터리_예측_경고는_30분_아래에서_한_번()
        {
            var warning = new ForecastWarning();
            Assert.False(warning.ShouldSend(null)); Assert.False(warning.ShouldSend(31)); Assert.True(warning.ShouldSend(30));
            Assert.False(warning.ShouldSend(25)); Assert.False(warning.ShouldSend(39)); Assert.False(warning.ShouldSend(28));
            Assert.False(warning.ShouldSend(45)); Assert.True(warning.ShouldSend(20));
        }

        [Fact]
        public void 휴대폰_알림_주제는_짐작하기_어려운_이름만()
        {
            Assert.False(NtfyTopic.Valid("")); Assert.False(NtfyTopic.Valid(null)); Assert.False(NtfyTopic.Valid("short"));
            Assert.False(NtfyTopic.Valid("한글주제이름입니다")); Assert.False(NtfyTopic.Valid("has space 123")); Assert.False(NtfyTopic.Valid("path/../escape"));
            var topic = NtfyTopic.Random(count => Enumerable.Range(0, count).Select(i => (byte)(i * 17)).ToArray());
            Assert.True(NtfyTopic.Valid(topic)); Assert.Equal(25, topic.Length);
        }

        [Fact]
        public void 프로필_네_가지와_요약()
        {
            Assert.All(AwakeProfile.Names, n => Assert.NotNull(AwakeProfile.Default(n)));
            Assert.Null(AwakeProfile.Default("없는 이름"));
            Assert.Equal("덮개 유지 · 화면 자동 꺼짐 허용 · 자동 켜기", AwakeProfile.Default("개발")!.Summary);
            Assert.Equal("덮개 열림만 · 화면 유지 · 자동 켜기 안 함", AwakeProfile.Default("회의")!.Summary);
            var seen = new HashSet<AwakeProfile>(AwakeProfile.Names.Select(n => AwakeProfile.Default(n)!));
            Assert.Equal(4, seen.Count);
        }
    }
}
