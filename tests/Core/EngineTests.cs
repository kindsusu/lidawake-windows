using System;
using System.Linq;
using LidAwake.Core;
using Xunit;

namespace LidAwake.CoreTests
{
    public class EngineTests
    {
        private static readonly string[] Claude = { "Claude" }, Nothing = new string[0];

        // ---- 켜고 끄기, 타이머 ----

        [Fact]
        public void 켜면_확인된_상태만_유지로_보이고_끄면_원래대로()
        {
            var pc = new Laptop();
            Assert.Equal(StartResult.Started, pc.Engine.Activate());
            var on = pc.Engine.Snapshot();
            Assert.Equal("덮개 닫아도 유지", on.Title); Assert.Equal(AwakeIcon.Sunrise, on.Icon); Assert.False(on.Warning); Assert.Equal(SessionMode.Manual, on.Mode);
            Assert.True(pc.Power.Held); Assert.Equal(0u, pc.Lid.AC); Assert.Equal(0u, pc.Lid.DC);
            pc.Engine.Deactivate();
            var off = pc.Engine.Snapshot();
            Assert.Equal("깨어있기 꺼짐", off.Title); Assert.False(off.Warning);
            Assert.False(pc.Power.Held); Assert.Equal(1u, pc.Lid.AC); Assert.Equal(1u, pc.Lid.DC);
        }

        [Fact]
        public void 타이머는_10분_전에_한_번_알리고_정한_시각에_끈다()
        {
            var pc = new Laptop();
            pc.Engine.Activate(30);
            Assert.Equal("30분", pc.Engine.Snapshot().TimeLeft); Assert.Equal("30", pc.Engine.Snapshot().TrayTime);
            pc.Run(19); Assert.Equal(0, pc.Count(NoticeKind.Timer));
            pc.Run(5); Assert.Equal(1, pc.Count(NoticeKind.Timer)); Assert.True(pc.Engine.Active);
            pc.Run(6); Assert.False(pc.Engine.Active); Assert.Equal(1u, pc.Lid.AC); Assert.Equal(1, pc.Count(NoticeKind.Timer));
            Assert.Contains("시간 종료", pc.Usage.History[0]);
        }

        [Fact]
        public void 연장하면_종료가_미뤄지고_10분_전_알림도_다시_온다()
        {
            var pc = new Laptop();
            Assert.False(pc.Engine.Extend(30));
            pc.Engine.Activate(15);
            pc.Run(6); Assert.Equal(1, pc.Count(NoticeKind.Timer));
            Assert.True(pc.Engine.Extend(15)); Assert.False(pc.Engine.Extend(45));
            pc.Run(9); Assert.True(pc.Engine.Active);
            pc.Run(8); Assert.Equal(2, pc.Count(NoticeKind.Timer));
            pc.Run(8); Assert.False(pc.Engine.Active);
        }

        [Fact]
        public void 끌_때까지_켜면_시간을_보이지_않고_연장도_없다()
        {
            var pc = new Laptop();
            pc.Engine.Activate();
            pc.Run(600);
            Assert.True(pc.Engine.Active); Assert.False(pc.Engine.Extend(15)); Assert.Equal("", pc.Engine.Snapshot().TimeLeft);
        }

        [Fact]
        public void 트레이의_남은_시간은_두_글자이고_끌_수_있다()
        {
            var pc = new Laptop();
            pc.Engine.Activate(120);
            Assert.Equal("2h", pc.Engine.Snapshot().TrayTime); Assert.Equal("2시간", pc.Engine.Snapshot().TimeLeft);
            pc.Settings.ShowTime = false;
            Assert.Equal("", pc.Engine.Snapshot().TrayTime);
        }

        [Fact]
        public void 요청이_거절되면_켜진_것처럼_보이지_않는다()
        {
            var pc = new Laptop();
            pc.Power.AllowHold = false;
            Assert.Equal(StartResult.Failed, pc.Engine.Activate());
            Assert.False(pc.Engine.Active); Assert.Empty(pc.Lid.Writes);
            Assert.Equal("잠자기 방지 실패", pc.Engine.Snapshot().Title); Assert.True(pc.Engine.Snapshot().Warning);
        }

        // ---- 복구 ----

        [Fact]
        public void 갑자기_죽었다_다시_켜지면_덮개_설정을_되돌린다()
        {
            var pc = new Laptop(1, 2);
            pc.Engine.Activate();
            pc.Boot();
            Assert.False(pc.Engine.Active); Assert.Equal(1u, pc.Lid.AC); Assert.Equal(2u, pc.Lid.DC);
            Assert.Contains("복구", pc.Usage.History[0]); Assert.False(pc.Engine.NeedsRecovery);
        }

        [Fact]
        public void 앱을_끝내면_설정을_되돌리고_나간다()
        {
            var pc = new Laptop();
            pc.Engine.Activate(60); pc.Engine.Shutdown();
            Assert.False(pc.Power.Held); Assert.Equal(1u, pc.Lid.AC); Assert.Empty(pc.Disk.Records);
        }

        [Fact]
        public void 복구에_실패하면_꺼짐으로_보이지_않고_다시_켜지도_않는다()
        {
            var pc = new Laptop();
            pc.Engine.Activate();
            pc.Lid.AllowWrite = false;
            pc.Engine.Deactivate();
            Assert.True(pc.Engine.NeedsRecovery); Assert.Equal(1, pc.Count(NoticeKind.Restore));
            Assert.Equal("설정 복구 필요", pc.Engine.Snapshot().Title); Assert.Equal(AwakeIcon.Warning, pc.Engine.Snapshot().Icon);
            Assert.Equal(StartResult.Restoring, pc.Engine.Activate());
            pc.Settings.AutoMode = true; pc.Engine.ApplyAuto(Claude); Assert.False(pc.Engine.Active);
            pc.Run(5); Assert.Equal(1, pc.Count(NoticeKind.Restore));
            pc.Lid.AllowWrite = true;
            pc.Engine.Recover();
            Assert.False(pc.Engine.NeedsRecovery); Assert.Equal(1u, pc.Lid.AC); Assert.Equal("깨어있기 꺼짐", pc.Engine.Snapshot().Title);
        }

        [Fact]
        public void 유지하는_동안_사용자가_덮개_설정을_바꾸면_따르고_경고한다()
        {
            var pc = new Laptop();
            pc.Engine.Activate();
            pc.Lid.AC = 2;
            pc.Run(1);
            Assert.Equal(2u, pc.Lid.AC); Assert.True(pc.Engine.Snapshot().Warning); Assert.NotEqual(AwakeIcon.Sunrise, pc.Engine.Snapshot().Icon);
            pc.Engine.Deactivate();
            Assert.Equal(2u, pc.Lid.AC); Assert.Equal(1u, pc.Lid.DC);
        }

        [Fact]
        public void 확인할_수_없거나_정책이_막으면_유지로_보이지_않는다()
        {
            var pc = new Laptop();
            pc.Lid.BlockAC = pc.Lid.BlockDC = true;
            pc.Engine.Activate();
            Assert.Contains("회사 정책", pc.Engine.Snapshot().Detail); Assert.True(pc.Engine.Snapshot().Warning);
            pc.Lid.BlockAC = pc.Lid.BlockDC = false; pc.Lid.Readable = false;
            Assert.Equal(AwakeIcon.Warning, pc.Engine.Snapshot().Icon);
            pc.Engine.Deactivate();
            Assert.True(pc.Engine.Snapshot().Warning);
        }

        [Fact]
        public void 원래_아무것도_안함이던_PC는_그대로_두고_꺼진_뒤에도_알려_준다()
        {
            var pc = new Laptop(0, 0);
            pc.Engine.Activate();
            Assert.Equal(AwakeIcon.Sunrise, pc.Engine.Snapshot().Icon); Assert.Empty(pc.Lid.Writes);
            pc.CloseLid(); pc.Engine.Deactivate(); pc.Pass(TimeSpan.FromSeconds(30));
            Assert.Empty(pc.Power.Slept); Assert.Contains("덮개를 닫아도 잠들지 않음", pc.Engine.Snapshot().Detail);
        }

        // ---- 배터리와 발열 ----

        [Fact]
        public void 배터리_25에서_경고하고_20_아래에서_끈다()
        {
            var pc = new Laptop();
            pc.Power.Set(26, false); pc.Engine.Activate(); pc.Engine.Tick();
            Assert.Equal(0, pc.Count(NoticeKind.Battery));
            pc.Power.Set(25, false); pc.Run(10); Assert.Equal(1, pc.Count(NoticeKind.Battery));
            pc.Power.Set(20, false); pc.Run(1); Assert.True(pc.Engine.Active); Assert.Equal(1, pc.Count(NoticeKind.Battery));
            pc.Power.Set(19, false); pc.Engine.Tick();
            Assert.False(pc.Engine.Active); Assert.Equal(1, pc.Count(NoticeKind.Cutoff)); Assert.Equal(1u, pc.Lid.DC);
        }

        [Fact]
        public void 보호_조건이면_처음부터_켜지_않는다()
        {
            var pc = new Laptop();
            pc.Power.Set(19, false);
            Assert.Equal(StartResult.Protected, pc.Engine.Activate()); Assert.False(pc.Power.Held); Assert.Empty(pc.Lid.Writes);
            pc.Settings.AutoMode = true; pc.Engine.ApplyAuto(Claude); Assert.False(pc.Engine.Active);
            pc.Power.Set(19, true); Assert.Equal(StartResult.Started, pc.Engine.Activate());
            pc.Engine.Deactivate(); pc.Settings.BatteryGuard = false; pc.Power.Set(5, false);
            Assert.Equal(StartResult.Started, pc.Engine.Activate());
        }

        [Fact]
        public void 배터리가_없는_PC에서도_켜진다()
        {
            var pc = new Laptop();
            pc.Power.State = null; pc.Power.HasLid = false;
            Assert.Equal(StartResult.Started, pc.Engine.Activate()); pc.Run(1);
            Assert.Equal("덮개가 없는 PC", pc.Engine.Snapshot().Detail); Assert.Contains("배터리 없음", pc.Engine.Snapshot().Protection);
        }

        [Fact]
        public void 열로_느려지면_경고하고_2분_이어지면_끈다()
        {
            var pc = new Laptop();
            pc.Engine.Activate();
            Assert.Contains("발열 지원 안 됨", pc.Engine.Snapshot().Protection);
            pc.Engine.FeedHeat(false); Assert.Contains("뜨거우면 끔", pc.Engine.Snapshot().Protection);
            for (var i = 0; i < 8; i++) { pc.Engine.FeedHeat(true); pc.Run(0.25); }
            Assert.True(pc.Engine.Active); Assert.Equal(1, pc.Count(NoticeKind.Heat));
            pc.Engine.FeedHeat(true);
            Assert.False(pc.Engine.Active); Assert.Equal(1, pc.Count(NoticeKind.Cutoff));
            Assert.Equal(StartResult.Protected, pc.Engine.Activate());
            pc.Settings.HeatGuard = false; Assert.Equal(StartResult.Started, pc.Engine.Activate());
        }

        [Theory]
        [InlineData(1u, true)]
        [InlineData(0u, false)]
        public void 보호_경고는_실제로_잠재울_때만_잠든다고_알린다(uint original, bool sleeps)
        {
            var pc = new Laptop(original, original);
            pc.Power.Set(40, false); pc.Engine.Activate(); pc.CloseLid();
            pc.Engine.FeedHeat(true); pc.Engine.FeedHeat(false);
            pc.Power.Set(25, false); pc.Engine.Tick();
            foreach (var kind in new[] { NoticeKind.Heat, NoticeKind.Battery })
            {
                var text = Assert.Single(pc.Notices, n => n.Kind == kind).Message;
                Assert.Equal(sleeps, text.Contains("노트북이 잠듭니다")); Assert.Equal(!sleeps, text.Contains("잠재우지는 않습니다"));
            }
            pc.Power.Set(19, false); pc.Run(5);
            Assert.False(pc.Engine.Active); Assert.Equal(sleeps, pc.Power.Slept.Count == 1);
        }

        [Fact]
        public void 덮개_설정을_바꿀_수_없으면_잠든다고_단정하지_않는다()
        {
            var pc = new Laptop();
            pc.Lid.BlockAC = pc.Lid.BlockDC = true;
            pc.Power.Set(25, false); pc.Engine.Activate(); pc.Engine.Tick();
            Assert.Contains("잠재우지 못할 수 있습니다", Assert.Single(pc.Notices, n => n.Kind == NoticeKind.Battery).Message);
        }

        [Fact]
        public void 배터리_소모가_빠르면_30분_전에_알린다()
        {
            var pc = new Laptop();
            pc.Power.Set(50, false); pc.Engine.Activate();
            for (var i = 1; i <= 10; i++) { pc.Run(1); pc.Power.Set(50 - i, false); }
            Assert.Equal(1, pc.Count(NoticeKind.Estimate));
        }

        // ---- 덮개가 닫힌 채 끝날 때 ----

        [Fact]
        public void 배터리_보호로_꺼지면_알린_뒤_잠재운다()
        {
            var pc = new Laptop();
            pc.Power.Set(40, false); pc.Engine.Activate(); pc.CloseLid();
            pc.Power.Set(19, false); pc.Engine.Tick();
            pc.Pass(TimeSpan.FromSeconds(2)); Assert.Empty(pc.Power.Slept);
            pc.Pass(TimeSpan.FromSeconds(1)); Assert.Equal(new[] { LidAction.Sleep }, pc.Power.Slept);
        }

        [Fact]
        public void 휴대폰_알림을_쓰면_8초_기다린다()
        {
            var pc = new Laptop();
            pc.Settings.NtfyTopic = "example-topic";
            pc.Power.Set(40, false); pc.Engine.Activate(); pc.CloseLid();
            pc.Power.Set(19, false); pc.Engine.Tick();
            pc.Pass(TimeSpan.FromSeconds(7)); Assert.Empty(pc.Power.Slept);
            pc.Pass(TimeSpan.FromSeconds(1)); Assert.Single(pc.Power.Slept);
        }

        [Theory]
        [InlineData("덮개를 열었다")]
        [InlineData("충전기를 꽂았다")]
        [InlineData("외부 화면을 연결했다")]
        [InlineData("원격으로 접속했다")]
        [InlineData("다시 켰다")]
        [InlineData("절전에서 깨어났다")]
        [InlineData("사용자가 덮개 설정을 바꿨다")]
        [InlineData("덮개 상태를 알 수 없다")]
        public void 기다리는_동안_상황이_바뀌면_잠재우지_않는다(string change)
        {
            var pc = new Laptop();
            pc.Power.Set(40, false); pc.Engine.Activate(); pc.CloseLid();
            pc.Power.Set(19, false); pc.Engine.Tick();
            switch (change)
            {
                case "덮개를 열었다": pc.OpenLid(); break;
                case "충전기를 꽂았다": pc.Power.Set(19, true); break;
                case "외부 화면을 연결했다": pc.Power.External = true; break;
                case "원격으로 접속했다": pc.Power.Remote = true; break;
                case "다시 켰다": pc.Settings.BatteryGuard = false; Assert.Equal(StartResult.Started, pc.Engine.Activate()); break;
                case "절전에서 깨어났다": pc.Engine.Woke(); break;
                case "사용자가 덮개 설정을 바꿨다": pc.Lid.DC = 0; break;
                case "덮개 상태를 알 수 없다": pc.Power.Position = LidPosition.Unknown; break;
            }
            pc.Pass(TimeSpan.FromSeconds(30));
            Assert.Empty(pc.Power.Slept);
        }

        [Fact]
        public void 타이머가_끝나면_다른_앱이_막고_있지_않을_때만_잠재운다()
        {
            foreach (var (others, sleeps) in new (bool?, bool)[] { (false, true), (true, false), (null, false) })
            {
                var pc = new Laptop();
                pc.Power.Others = others;
                pc.Engine.Activate(15); pc.CloseLid(); pc.Run(16);
                Assert.False(pc.Engine.Active); Assert.Equal(sleeps, pc.Power.Slept.Count == 1);
            }
        }

        [Fact]
        public void 원래_덮개_동작을_따르되_종료는_절전으로_대신한다()
        {
            foreach (var (original, expected) in new[] { (1u, 1u), (2u, 2u), (3u, 1u) })
            {
                var pc = new Laptop(original, original);
                pc.Engine.Activate(15); pc.CloseLid(); pc.Run(16);
                Assert.Equal(new[] { expected }, pc.Power.Slept);
            }
        }

        [Fact]
        public void 덮개가_열려_있으면_꺼져도_잠재우지_않는다()
        {
            var pc = new Laptop();
            pc.Engine.Activate(15); pc.Run(16);
            Assert.Empty(pc.Power.Slept);
        }

        // ---- 충전기 연결 중에만 ----

        [Fact]
        public void 충전기를_빼면_덮개_유지만_풀고_알린다()
        {
            var pc = new Laptop();
            pc.Settings.OnlyOnAC = true;
            pc.Engine.Activate(); Assert.Equal(0u, pc.Lid.AC); Assert.Equal(1u, pc.Lid.DC);
            pc.CloseLid(); pc.Power.Set(80, false); pc.Engine.Tick();
            Assert.Equal(1, pc.Count(NoticeKind.Unplug)); Assert.True(pc.Engine.Active);
            Assert.Equal("덮개를 열어 둔 동안만 유지", pc.Engine.Snapshot().Title);
            pc.Pass(TimeSpan.FromSeconds(3)); Assert.Single(pc.Power.Slept);
        }

        [Fact]
        public void 충전기를_다시_꽂으면_잠재우지_않는다()
        {
            var pc = new Laptop();
            pc.Settings.OnlyOnAC = true;
            pc.Engine.Activate(); pc.CloseLid(); pc.Power.Set(80, false); pc.Engine.Tick();
            pc.Power.Set(80, true); pc.Pass(TimeSpan.FromSeconds(30));
            Assert.Empty(pc.Power.Slept);
        }

        [Fact]
        public void 충전기를_먼저_빼고_외부_화면을_나중에_빼도_잠재운다()
        {
            var pc = new Laptop();
            pc.Settings.OnlyOnAC = true; pc.Power.External = true;
            pc.Engine.Activate(); pc.CloseLid(); pc.Power.Set(80, false); pc.Run(1);
            Assert.Empty(pc.Power.Slept); Assert.True(pc.Power.Held);
            pc.Power.External = false; pc.Engine.Tick();
            pc.Pass(TimeSpan.FromSeconds(3)); Assert.Single(pc.Power.Slept);
        }

        [Fact]
        public void 충전기가_빠져_잠재울_때는_유지_요청을_먼저_놓고_덮개를_열면_다시_건다()
        {
            var pc = new Laptop();
            pc.Settings.OnlyOnAC = true; pc.Power.ModernStandby = true;
            pc.Engine.Activate(); pc.CloseLid(); Assert.True(pc.Power.Held);
            var pulses = pc.Power.Pulses;
            pc.Power.Set(80, false); pc.Engine.Tick();
            Assert.False(pc.Power.Held); pc.Pass(TimeSpan.FromSeconds(3)); Assert.Single(pc.Power.Slept);
            pc.Engine.Tick(); Assert.Equal(pulses, pc.Power.Pulses); Assert.False(pc.Power.Held); Assert.True(pc.Engine.Active);
            pc.OpenLid(); Assert.True(pc.Power.Held);
            pc.CloseLid(); pc.Power.Set(80, true); pc.Engine.Tick(); Assert.True(pc.Power.Held);
        }

        [Fact]
        public void 덮개가_닫힌_채_저절로_깨어나면_다시_재우는_일은_Windows에_맡긴다()
        {
            var pc = new Laptop();
            pc.Settings.OnlyOnAC = true;
            pc.Engine.Activate(); pc.CloseLid(); pc.Power.Set(80, false); pc.Engine.Tick();
            pc.Pass(TimeSpan.FromSeconds(3)); Assert.Single(pc.Power.Slept);
            pc.Engine.Woke(); pc.Run(2); Assert.Single(pc.Power.Slept); Assert.False(pc.Power.Held);
            pc.OpenLid(); pc.CloseLid(); pc.Engine.Tick(); pc.Pass(TimeSpan.FromSeconds(3)); Assert.Equal(2, pc.Power.Slept.Count);
        }

        [Fact]
        public void 예약한_사이_잠들었다_깨어나면_덮개를_연_사람을_다시_재우지_않는다()
        {
            var pc = new Laptop();
            pc.Settings.OnlyOnAC = true;
            pc.Engine.Activate(); pc.CloseLid(); pc.Power.Set(80, false); pc.Engine.Tick();
            pc.Sleep(TimeSpan.FromHours(1)); Assert.Empty(pc.Power.Slept);     // 덮개는 열렸지만 알림이 아직 오지 않았다
            pc.Pass(TimeSpan.FromSeconds(1)); pc.OpenLid(); pc.Run(1);
            Assert.Empty(pc.Power.Slept); Assert.True(pc.Power.Held);
        }

        [Fact]
        public void 알림_소리가_잠자기를_막는_동안_기다렸다가_잠재운다()
        {
            var pc = new Laptop();
            var job = new JobIdentity(100, "ffmpeg", 1);
            pc.Running.Add(job); pc.Engine.Activate(linked: new[] { job }); pc.CloseLid();
            pc.Running.Remove(job); pc.Engine.Tick(); Assert.Equal(1, pc.Count(NoticeKind.Jobs));
            pc.Power.Others = true; pc.Pass(TimeSpan.FromSeconds(3)); pc.Pass(TimeSpan.FromSeconds(5)); Assert.Empty(pc.Power.Slept);
            pc.Power.Others = false; pc.Pass(TimeSpan.FromSeconds(5)); Assert.Single(pc.Power.Slept);
            pc.Run(5); Assert.Single(pc.Power.Slept);
        }

        [Fact]
        public void 다른_앱이_계속_막으면_1분_뒤에는_더_시도하지_않는다()
        {
            var pc = new Laptop();
            pc.Power.Others = true; pc.Engine.Activate(15); pc.CloseLid(); pc.Run(17);
            Assert.False(pc.Engine.Active);
            pc.Power.Others = false; pc.Run(5); Assert.Empty(pc.Power.Slept);
        }

        [Fact]
        public void 기다리는_동안_덮개를_열면_다시_시도하지_않는다()
        {
            var pc = new Laptop();
            pc.Power.Others = true; pc.Engine.Activate(15); pc.CloseLid();
            pc.Pass(TimeSpan.FromMinutes(15)); pc.Engine.Tick(); pc.Pass(TimeSpan.FromSeconds(3));
            pc.OpenLid(); pc.CloseLid(); pc.Power.Others = false; pc.Run(2);
            Assert.Empty(pc.Power.Slept);
        }

        [Fact]
        public void 활성_구성표를_읽지_못한_채_끄면_복구됐다고_하지_않는다()
        {
            var pc = new Laptop();
            pc.Engine.Activate(); Assert.Equal(0u, pc.Lid.AC);
            pc.Lid.Known = false; pc.Engine.Deactivate();
            Assert.True(pc.Engine.NeedsRecovery); Assert.NotEmpty(pc.Disk.Records);
            var applied = pc.Lid.Applied;
            pc.Lid.Known = true; pc.Engine.Recover();
            Assert.False(pc.Engine.NeedsRecovery); Assert.Equal(applied + 1, pc.Lid.Applied); Assert.Empty(pc.Disk.Records); Assert.Equal(1u, pc.Lid.AC);
        }

        // ---- 자동 켜기 ----

        [Fact]
        public void 대상이_실행되면_켜고_모두_끝나면_끈다()
        {
            var pc = new Laptop();
            pc.Settings.AutoMode = true;
            pc.Engine.ApplyAuto(Claude);
            Assert.True(pc.Engine.AutoStarted); Assert.Equal("Claude 실행 중", pc.Engine.Snapshot().AutoReason);
            pc.Engine.ApplyAuto(new[] { "Claude", "다운로드" }); Assert.Equal("Claude, 다운로드 실행 중", pc.Engine.Snapshot().AutoReason);
            pc.Engine.ApplyAuto(Nothing); Assert.False(pc.Engine.Active);
            pc.Engine.ApplyAuto(Claude); Assert.True(pc.Engine.Active);
        }

        [Fact]
        public void 손으로_끄면_대상이_모두_끝날_때까지_다시_켜지_않는다()
        {
            var pc = new Laptop();
            pc.Settings.AutoMode = true;
            pc.Engine.ApplyAuto(Claude); pc.Engine.Deactivate();
            pc.Engine.ApplyAuto(Claude); Assert.False(pc.Engine.Active); Assert.Contains("일시 중지", pc.Engine.Snapshot().AutoReason);
            pc.Engine.ApplyAuto(Nothing); pc.Engine.ApplyAuto(Claude); Assert.True(pc.Engine.Active);
        }

        [Fact]
        public void 배터리_보호로_꺼지면_충전기를_연결할_때_다시_켠다()
        {
            var pc = new Laptop();
            pc.Settings.AutoMode = true;
            pc.Power.Set(40, false); pc.Engine.ApplyAuto(Claude); pc.Power.Set(19, false); pc.Engine.Tick();
            Assert.False(pc.Engine.Active); Assert.Contains("충전기를 연결하면", pc.Engine.Snapshot().AutoReason);
            // 잔량 표시가 20%를 오르내려도 충전기 없이는 켜고 끄기를 되풀이하지 않는다.
            pc.Power.Set(20, false); pc.Engine.ApplyAuto(Claude); Assert.False(pc.Engine.Active);
            pc.Power.Set(20, true); pc.Engine.ApplyAuto(Claude);
            Assert.True(pc.Engine.Active); Assert.True(pc.Engine.AutoStarted); Assert.Equal(1, pc.Count(NoticeKind.Cutoff));
            // 그 뒤 손으로 끄면 충전 중이어도 평소처럼 다시 켜지 않는다.
            pc.Engine.Deactivate(); pc.Engine.ApplyAuto(Claude); Assert.False(pc.Engine.Active);
        }

        [Fact]
        public void 손으로_끈_것과_발열로_꺼진_것은_충전기를_연결해도_다시_켜지_않는다()
        {
            var pc = new Laptop();
            pc.Settings.AutoMode = true;
            pc.Power.Set(40, false); pc.Engine.ApplyAuto(Claude); pc.Engine.Deactivate();
            pc.Power.Set(19, false); pc.Engine.Tick(); pc.Power.Set(19, true); pc.Engine.ApplyAuto(Claude);
            Assert.False(pc.Engine.Active);

            var hot = new Laptop();
            hot.Settings.AutoMode = true; hot.Power.Set(40, false); hot.Engine.ApplyAuto(Claude);
            for (var i = 0; i < 9; i++) { hot.Engine.FeedHeat(true); hot.Run(0.25); }
            Assert.False(hot.Engine.Active);
            hot.Engine.FeedHeat(false); hot.Power.Set(40, true); hot.Engine.ApplyAuto(Claude);
            Assert.False(hot.Engine.Active); Assert.Contains("일시 중지", hot.Engine.Snapshot().AutoReason);
        }

        [Fact]
        public void 직접_켠_것은_대상이_없어도_끄지_않는다()
        {
            var pc = new Laptop();
            pc.Settings.AutoMode = true;
            pc.Engine.Activate(); pc.Engine.ApplyAuto(Nothing); Assert.True(pc.Engine.Active);
            pc.Engine.ReturnToAuto(); Assert.True(pc.Engine.AutoStarted);
            pc.Engine.ApplyAuto(Nothing); Assert.False(pc.Engine.Active);
            pc.Engine.ApplyAuto(Claude); Assert.True(pc.Engine.Active);
        }

        [Fact]
        public void 자동_켜기나_감지_방식을_바꿔도_진행_중인_유지는_끊지_않는다()
        {
            var pc = new Laptop();
            pc.Settings.AutoMode = true; pc.Engine.ApplyAuto(Claude);
            pc.Engine.SetAutoMode(false); Assert.True(pc.Engine.Active); Assert.False(pc.Engine.AutoStarted);
            pc.Engine.Deactivate(); pc.Engine.SetAutoMode(true); pc.Engine.ApplyAuto(Nothing); pc.Engine.ApplyAuto(Claude);
            pc.Engine.SetSmart(true); Assert.True(pc.Engine.Active); Assert.False(pc.Engine.AutoStarted); Assert.True(pc.Settings.Smart);
        }

        // ---- 이동 모드, 작업 연결, 프로필 ----

        [Fact]
        public void 이동_모드는_유지를_풀고_모든_켜기를_막는다()
        {
            var pc = new Laptop();
            pc.Settings.AutoMode = true; pc.Engine.Activate(60);
            pc.Engine.SetTravel(true);
            Assert.False(pc.Engine.Active); Assert.Equal(1u, pc.Lid.AC); Assert.Equal(AwakeIcon.Bag, pc.Engine.Snapshot().Icon);
            Assert.Equal(StartResult.Travel, pc.Engine.Activate()); pc.Engine.ApplyAuto(Claude); Assert.False(pc.Engine.Active);
            Assert.False(pc.Engine.Snapshot().Warning);
            pc.Power.Others = true; pc.Engine.Refresh(); Assert.True(pc.Engine.Snapshot().Warning); Assert.Contains("다른 앱", pc.Engine.Snapshot().OtherAwake);
            pc.Boot(); Assert.True(pc.Engine.Travel);
            pc.Engine.SetTravel(false); pc.Engine.ApplyAuto(Claude); Assert.True(pc.Engine.Active);
        }

        [Fact]
        public void 연결한_작업이_모두_끝나면_알리고_끈다()
        {
            var pc = new Laptop();
            var a = new JobIdentity(100, "ffmpeg", 1); var b = new JobIdentity(200, "python", 2);
            pc.Running.Add(a); pc.Running.Add(b);
            pc.Engine.Activate(linked: new[] { a, b });
            Assert.Equal(new[] { "ffmpeg · 100", "python · 200" }, pc.Engine.Snapshot().Jobs); Assert.Equal(SessionMode.Jobs, pc.Engine.Snapshot().Mode);
            pc.Running.Remove(a); pc.Running.Add(new JobIdentity(100, "ffmpeg", 99)); pc.Run(1);
            Assert.True(pc.Engine.Active); Assert.Equal(b, Assert.Single(pc.Engine.Jobs)); Assert.Equal(0, pc.Count(NoticeKind.Jobs));
            pc.Running.Remove(b); pc.Run(1);
            Assert.False(pc.Engine.Active); Assert.Contains("작업 2개", pc.Notices.Single(n => n.Kind == NoticeKind.Jobs).Message);
        }

        [Fact]
        public void 프로필은_타이머와_보호_설정을_건드리지_않는다()
        {
            var pc = new Laptop();
            pc.Settings.HeatGuard = false;
            pc.Engine.Activate(60); var end = pc.Engine.EndsAt;
            Assert.True(pc.Engine.ApplyProfile("회의"));
            Assert.Equal(end, pc.Engine.EndsAt); Assert.True(pc.Settings.BatteryGuard); Assert.False(pc.Settings.HeatGuard);
            Assert.True(pc.Power.Display); Assert.Equal(1u, pc.Lid.AC); Assert.Equal("회의", pc.Engine.Snapshot().Profile);
            pc.Engine.SetLidMode(true); Assert.Equal("사용자 설정", pc.Engine.Snapshot().Profile); Assert.Equal(0u, pc.Lid.AC);
            pc.Engine.SaveProfile("외출"); Assert.Equal("외출", pc.Engine.Snapshot().Profile); Assert.True(pc.Settings.Profile("외출")!.Display);
            Assert.False(pc.Engine.ApplyProfile("없는 이름"));
        }

        [Fact]
        public void 화면_설정을_바꾸지_못하면_이전_값을_지킨다()
        {
            var pc = new Laptop();
            pc.Engine.Activate(); pc.Power.AllowHold = false;
            Assert.False(pc.Engine.SetDisplay(true)); Assert.False(pc.Settings.KeepDisplay);
            Assert.False(pc.Engine.ApplyProfile("회의")); Assert.True(pc.Settings.LidMode); Assert.True(pc.Engine.Active);
        }

        [Fact]
        public void 모던_스탠바이는_덮개가_닫힌_동안만_화면_요청을_더한다()
        {
            var pc = new Laptop();
            pc.Power.ModernStandby = true; pc.Power.Set(80, false);
            pc.Engine.Activate(); Assert.False(pc.Power.Display); Assert.Contains("충전기를 연결", pc.Engine.Snapshot().Caution);
            pc.CloseLid(); Assert.True(pc.Power.Display);
            pc.Power.External = true; pc.Engine.Tick(); Assert.False(pc.Power.Display);
            pc.Power.External = false; pc.OpenLid(); Assert.False(pc.Power.Display);
            pc.Power.Set(80, true); Assert.Equal("", pc.Engine.Snapshot().Caution);
        }

        [Fact]
        public void 알림을_끄면_보내지_않고_기록_지우기는_모두_지운다()
        {
            var pc = new Laptop();
            pc.Settings.WarnEnabled = false; pc.Engine.Activate(15); pc.Run(16);
            Assert.Empty(pc.Notices); Assert.NotEmpty(pc.Usage.History);
            pc.Engine.ClearHistory(); Assert.Empty(pc.Engine.Snapshot().History);
        }
    }
}
