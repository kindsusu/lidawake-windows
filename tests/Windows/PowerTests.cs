using System;
using LidAwake.Core;
using LidAwake.Native;
using Microsoft.Win32;
using Xunit;
using Xunit.Abstractions;

namespace LidAwake.WindowsTests
{
    /// <summary>실제 전원 구성표의 덮개 값을 바꿨다가 되돌린다. 중간에 실패해도 처음 값으로 돌려놓는다.</summary>
    public sealed class PowerTests : IDisposable
    {
        private readonly PowerSchemes schemes = new PowerSchemes();
        private readonly Guid active;
        private readonly uint ac, dc;
        private readonly ITestOutputHelper output;

        public PowerTests(ITestOutputHelper output)
        {
            this.output = output;
            active = schemes.ActiveScheme() ?? throw new InvalidOperationException("활성 전원 구성표를 읽지 못함");
            ac = schemes.Read(active, PowerSide.AC) ?? throw new InvalidOperationException("덮개 값(충전기)을 읽지 못함");
            dc = schemes.Read(active, PowerSide.DC) ?? throw new InvalidOperationException("덮개 값(배터리)을 읽지 못함");
            output.WriteLine($"구성표 {active}, 처음 덮개 값 충전기 {ac} 배터리 {dc}");
        }

        public void Dispose()
        {
            schemes.Write(active, PowerSide.AC, ac);
            schemes.Write(active, PowerSide.DC, dc);
            schemes.Apply(active);
        }

        private void Prepare(uint onAC, uint onDC)
        {
            Assert.True(schemes.Write(active, PowerSide.AC, onAC)); Assert.True(schemes.Write(active, PowerSide.DC, onDC)); Assert.True(schemes.Apply(active));
        }

        [Fact]
        public void 실제_구성표를_바꾸고_강제_종료_뒤처럼_다시_열어_되돌린다()
        {
            Prepare(1, 2);
            using (var folder = new TempFolder())
            {
                var store = new FileStore(folder.Path);
                var lease = LeaseFile.Open(store);
                Assert.True(lease.Reconcile(new LidWant { AC = true, DC = true }));
                Assert.Equal(LidEffect.Held, lease.Effect(PowerSide.AC));
                Assert.Equal(new uint[] { 0, 0 }, Tool.LidIndexes(active));
                Assert.Contains("\"Original\":2", store.Read(LeaseFile.FileName));
                using (var once = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\RunOnce"))
                    Assert.EndsWith("--restore", once!.GetValue("LidAwakeRestore") as string);

                var next = LeaseFile.Open(store);
                Assert.True(next.Owned);
                Assert.True(next.Reconcile(LidWant.None, true));
                Assert.Equal(new uint[] { 1, 2 }, Tool.LidIndexes(active));
                Assert.Null(store.Read(LeaseFile.FileName));
                using (var once = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\RunOnce"))
                    Assert.Null(once?.GetValue("LidAwakeRestore"));
            }
        }

        [Fact]
        public void 충전기_쪽만_바꾸면_배터리_쪽은_그대로다()
        {
            Prepare(1, 1);
            using (var folder = new TempFolder())
            {
                var lease = LeaseFile.Open(new FileStore(folder.Path));
                Assert.True(lease.Reconcile(new LidWant { AC = true }));
                Assert.Equal(new uint[] { 0, 1 }, Tool.LidIndexes(active));
                Assert.True(lease.Reconcile(LidWant.None));
                Assert.Equal(new uint[] { 1, 1 }, Tool.LidIndexes(active));
            }
        }

        [Fact]
        public void 없는_구성표는_없다고_하고_적용하지_않는다()
        {
            var none = Guid.NewGuid();
            Assert.True(schemes.SchemeExists(active)); Assert.False(schemes.SchemeExists(none));
            Assert.Null(schemes.Read(none, PowerSide.AC)); Assert.False(schemes.Apply(none));
            Assert.Equal(active, schemes.ActiveScheme());
        }

        [Fact]
        public void 잠자기_방지_요청이_시스템에_등록되고_화면_요청은_따로_움직인다()
        {
            using (var power = new PowerHost(() => IntPtr.Zero))
            {
                output.WriteLine($"덮개 있음 {power.HasLid}, 모던 스탠바이 {power.ModernStandby}, 배터리 {power.Battery()?.Percent.ToString() ?? "없음"}, 외부 화면 {power.HasExternalDisplay()}, 원격 {power.IsRemoteSession()}");
                output.WriteLine($"요청 전 다른 앱의 요청 {power.Holding()}");
                Assert.True(power.Hold(false)); Assert.True(power.Holding());
                Assert.True(power.Hold(true)); Assert.True(power.Hold(false));
                power.Invalidate(); Assert.True(power.Hold(true)); Assert.True(power.Holding());
                power.Pulse(false);
                power.Release(); output.WriteLine($"해제 뒤 {power.Holding()}");
            }
        }

        [Fact]
        public void 발열은_읽거나_지원_안_됨으로_알리고_멈추지_않는다()
        {
            using (var heat = new HeatReader())
                for (var i = 0; i < 3; i++) output.WriteLine("발열로 성능 낮춤: " + (heat.Throttled()?.ToString() ?? "지원 안 됨"));
        }
    }
}
