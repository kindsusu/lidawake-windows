using System;
using System.Collections.Generic;
using LidAwake.Core;
using Xunit;

namespace LidAwake.CoreTests
{
    public class LidLeaseTests
    {
        private static readonly LidWant Both = new LidWant { AC = true, DC = true };
        private static readonly LidWant OnlyAC = new LidWant { AC = true };

        [Fact]
        public void 켜면_바꾸고_끄면_원래_값으로_돌린다()
        {
            var lid = new FakeLid(1, 2); var disk = new FakeDisk(); var lease = disk.Open(lid);
            Assert.True(lease.Reconcile(Both));
            Assert.Equal(0u, lid.AC); Assert.Equal(0u, lid.DC);
            Assert.Equal(LidEffect.Held, lease.Effect(PowerSide.AC));
            Assert.Equal(1u, lease.Original(PowerSide.AC)); Assert.Equal(2u, lease.Original(PowerSide.DC));
            Assert.Equal(2, disk.Records.Count);
            Assert.True(lease.Reconcile(LidWant.None));
            Assert.Equal(1u, lid.AC); Assert.Equal(2u, lid.DC);
            Assert.False(lease.Owned); Assert.False(lease.Restoring); Assert.Empty(disk.Records);
            Assert.Equal(2, lid.Applied);
        }

        [Fact]
        public void 처음부터_아무것도_안함이면_건드리지도_되돌리지도_않는다()
        {
            var lid = new FakeLid(0, 0); var disk = new FakeDisk(); var lease = disk.Open(lid);
            Assert.True(lease.Reconcile(Both));
            Assert.Equal(LidEffect.External, lease.Effect(PowerSide.AC));
            Assert.True(lease.Reconcile(LidWant.None));
            Assert.Empty(lid.Writes); Assert.Empty(disk.Records);
        }

        [Fact]
        public void 충전기_연결_중에만이면_배터리_쪽_값은_그대로_둔다()
        {
            var lid = new FakeLid(); var lease = new FakeDisk().Open(lid);
            Assert.True(lease.Reconcile(OnlyAC));
            Assert.Equal(0u, lid.AC); Assert.Equal(1u, lid.DC);
            Assert.True(lease.Reconcile(Both)); Assert.Equal(0u, lid.DC);
            Assert.True(lease.Reconcile(OnlyAC)); Assert.Equal(1u, lid.DC);
        }

        [Fact]
        public void 강제_종료_뒤_다시_실행하면_저장한_기록으로_되돌린다()
        {
            var lid = new FakeLid(3, 2); var disk = new FakeDisk();
            disk.Open(lid).Reconcile(Both);
            var next = disk.Open(lid);
            Assert.True(next.Owned);
            Assert.True(next.Reconcile(LidWant.None, true));
            Assert.Equal(3u, lid.AC); Assert.Equal(2u, lid.DC); Assert.Empty(disk.Records);
        }

        [Fact]
        public void 값을_바꾸기_전에_디스크에_먼저_남긴다()
        {
            var lid = new FakeLid(); var disk = new FakeDisk { AllowSave = false }; var lease = disk.Open(lid);
            Assert.False(lease.Reconcile(Both));
            Assert.Empty(lid.Writes); Assert.False(lease.Owned);
        }

        [Fact]
        public void 복구가_안_되면_세_번만_시도하고_복구_필요로_남긴다()
        {
            var lid = new FakeLid(); var disk = new FakeDisk(); var lease = disk.Open(lid);
            lease.Reconcile(OnlyAC);
            lid.Writes.Clear(); lid.AllowWrite = false;
            for (var i = 0; i < 7; i++) Assert.False(lease.Reconcile(LidWant.None));
            Assert.Equal(3, lid.Writes.Count);
            Assert.True(lease.Restoring); Assert.True(lease.Owned); Assert.Single(disk.Records);
            lid.AllowWrite = true;
            Assert.False(lease.Reconcile(LidWant.None));
            Assert.True(lease.Reconcile(LidWant.None, true));
            Assert.False(lease.Restoring); Assert.Equal(1u, lid.AC); Assert.Empty(disk.Records);
        }

        [Fact]
        public void 값은_돌아왔지만_적용이_안_되면_복구된_것으로_보지_않는다()
        {
            var lid = new FakeLid(); var disk = new FakeDisk(); var lease = disk.Open(lid);
            lease.Reconcile(OnlyAC);
            lid.AllowApply = false;
            Assert.False(lease.Reconcile(LidWant.None));
            Assert.True(lease.Restoring); Assert.Single(disk.Records);
            lid.AllowApply = true;
            Assert.True(lease.Reconcile(LidWant.None, true));
            Assert.Empty(disk.Records);
        }

        [Fact]
        public void 적용이_안_되면_유지_중으로_보이지_않는다()
        {
            var lid = new FakeLid { AllowApply = false }; var lease = new FakeDisk().Open(lid);
            Assert.False(lease.Reconcile(OnlyAC));
            Assert.NotEqual(LidEffect.Held, lease.Effect(PowerSide.AC));
        }

        [Fact]
        public void 그_사이_사용자가_바꾼_값은_덮어쓰지_않는다()
        {
            var lid = new FakeLid(); var disk = new FakeDisk(); var lease = disk.Open(lid);
            lease.Reconcile(Both);
            lid.AC = 2; lid.Writes.Clear();
            Assert.False(lease.Reconcile(Both));
            Assert.False(lease.Reconcile(Both));
            Assert.Empty(lid.Writes); Assert.Equal(2u, lid.AC);
            Assert.Equal(LidEffect.Normal, lease.Effect(PowerSide.AC));
            Assert.True(lease.Reconcile(LidWant.None));
            Assert.Equal(2u, lid.AC); Assert.Equal(1u, lid.DC); Assert.Empty(disk.Records);
        }

        [Fact]
        public void 사용자가_바꿨어도_다시_켜면_새_값을_원래_값으로_삼는다()
        {
            var lid = new FakeLid(); var lease = new FakeDisk().Open(lid);
            lease.Reconcile(OnlyAC); lid.AC = 2; lease.Reconcile(OnlyAC);
            Assert.True(lease.Reconcile(OnlyAC, true));
            Assert.Equal(0u, lid.AC);
            lease.Reconcile(LidWant.None);
            Assert.Equal(2u, lid.AC);
        }

        [Fact]
        public void 회사_정책이_막으면_쓰지_않고_막힘으로_보인다()
        {
            var lid = new FakeLid { BlockAC = true, BlockDC = true }; var lease = new FakeDisk().Open(lid);
            Assert.False(lease.Reconcile(Both));
            Assert.Empty(lid.Writes); Assert.Equal(LidEffect.Blocked, lease.Effect(PowerSide.AC));
        }

        [Fact]
        public void 전원_모드를_바꾸면_이전_구성표를_되돌리고_새_구성표를_바꾼다()
        {
            var lid = new FakeLid(1, 1); var disk = new FakeDisk(); var lease = disk.Open(lid);
            lease.Reconcile(Both);
            var old = lid.Active; var next = Guid.NewGuid();
            lid.Schemes[next] = new uint[] { 2, 3 }; lid.Active = next;
            Assert.True(lease.Reconcile(Both));
            Assert.Equal(new uint[] { 1, 1 }, lid.Schemes[old]);
            Assert.Equal(new uint[] { 0, 0 }, lid.Schemes[next]);
            Assert.True(lease.Reconcile(LidWant.None));
            Assert.Equal(new uint[] { 2, 3 }, lid.Schemes[next]); Assert.Empty(disk.Records);
        }

        [Fact]
        public void 지워진_구성표의_기록은_버린다()
        {
            var lid = new FakeLid(); var disk = new FakeDisk(); var lease = disk.Open(lid);
            lease.Reconcile(Both);
            var old = lid.Active; lid.Active = Guid.NewGuid(); lid.Schemes[lid.Active] = new uint[] { 1, 1 }; lid.Schemes.Remove(old);
            Assert.True(lease.Reconcile(LidWant.None));
            Assert.Empty(disk.Records); Assert.False(lease.Restoring);
        }

        [Fact]
        public void 읽을_수_없으면_알_수_없음이고_복구된_것으로_보지_않는다()
        {
            var lid = new FakeLid(); var lease = new FakeDisk().Open(lid);
            lease.Reconcile(Both);
            lid.Readable = false;
            Assert.Equal(LidEffect.Unknown, lease.Effect(PowerSide.AC));
            Assert.False(lease.Reconcile(LidWant.None)); Assert.True(lease.Restoring);
            lid.Readable = true;
            Assert.True(lease.Reconcile(LidWant.None)); Assert.Equal(1u, lid.AC);
        }

        [Fact]
        public void 활성_구성표를_모르는_동안에는_바꾸지도_되돌리지도_않는다()
        {
            var lid = new FakeLid { Known = false }; var lease = new FakeDisk().Open(lid);
            Assert.False(lease.Reconcile(Both)); Assert.Empty(lid.Writes);
            lid.Known = true; Assert.True(lease.Reconcile(Both));
            lid.Known = false; lid.Writes.Clear();
            Assert.False(lease.Reconcile(Both)); Assert.Empty(lid.Writes);
        }

        [Fact]
        public void 손상된_기록은_믿지_않는다()
        {
            var lid = new FakeLid(0, 0);
            var disk = new FakeDisk { Records = new List<LidRecord>
            {
                new LidRecord { Scheme = Guid.Empty, Side = PowerSide.AC, Original = 1 },
                new LidRecord { Scheme = lid.Active, Side = PowerSide.AC, Original = 9 },
                new LidRecord { Scheme = lid.Active, Side = (PowerSide)7, Original = 1 },
                null!
            } };
            var lease = disk.Open(lid);
            Assert.False(lease.Owned);
            Assert.True(lease.Reconcile(LidWant.None)); Assert.Empty(lid.Writes);
        }
    }
}
