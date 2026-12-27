using System;
using System.Collections.Generic;
using System.Linq;
using LidAwake.Core;
using Xunit;

namespace LidAwake.CoreTests
{
    public class BarTests
    {
        private static KeyValuePair<int, int>[] Spans(params int[] ends) =>
            Enumerable.Range(0, ends.Length / 2).Select(i => new KeyValuePair<int, int>(ends[2 * i], ends[2 * i + 1])).ToArray();

        [Fact]
        public void 자리를_정하지_않았으면_시계_쪽_끝에_둔다()
        {
            Assert.Equal(868, BarPlace.Find(null, 132, 4, 868, Spans(), Spans(), 4));
            Assert.Equal(300, BarPlace.Find(300, 132, 4, 868, Spans(), Spans(), 4));
            Assert.Equal(4, BarPlace.Find(-500, 132, 4, 868, Spans(), Spans(), 4));
            Assert.Equal(868, BarPlace.Find(5000, 132, 4, 868, Spans(), Spans(), 4));
        }

        [Fact]
        public void 다른_막대와_겹치면_가장_가까운_빈_자리로_비킨다()
        {
            // 시계 바로 왼쪽을 다른 막대가 쓰고 있으면 그 왼쪽에 선다.
            Assert.Equal(934 - 132 - 4, BarPlace.Find(null, 132, 4, 868, Spans(934, 1000), Spans(), 4));
            // 왼쪽 끝에 붙어 있는 막대 두 개 사이에서 오가지 않고 그 오른쪽으로 나온다.
            Assert.Equal(338, BarPlace.Find(100, 132, 4, 868, Spans(8, 169, 173, 334), Spans(), 4));
            Assert.Equal(338, BarPlace.Find(200, 132, 4, 868, Spans(173, 334, 8, 169), Spans(), 4));
        }

        [Fact]
        public void 앱_아이콘을_덮지_않고_자리가_없으면_왼쪽_끝으로_간다()
        {
            // 가운데 정렬: 시작 298부터 마지막 아이콘 끝까지
            Assert.Equal(868, BarPlace.Find(null, 132, 4, 868, Spans(), Spans(298, 322, 700, 740), 4));
            Assert.Equal(864 - 132 - 4, BarPlace.Find(null, 132, 4, 868, Spans(864, 1000), Spans(298, 600), 4));
            Assert.Equal(4, BarPlace.Find(null, 132, 4, 868, Spans(), Spans(298, 322, 850, 890), 4));
            Assert.Equal(173, BarPlace.Find(null, 132, 4, 868, Spans(8, 169), Spans(310, 900), 4));
            // 시계 쪽 단추는 막대가 갈 수 있는 자리 밖이라 셈에 넣지 않는다.
            Assert.Equal(868, BarPlace.Find(null, 132, 4, 868, Spans(), Spans(298, 600, 1005, 1100), 4));
            // 사용자가 놓은 자리는 가장 가까운 빈 곳으로만 비킨다.
            Assert.Equal(298 - 132 - 4, BarPlace.Find(200, 132, 4, 868, Spans(), Spans(298, 890), 4));
            Assert.Null(BarPlace.Find(null, 132, 4, 868, Spans(), Spans(0, 980), 4));
        }

        [Fact]
        public void 빈자리가_없으면_놓지_않는다()
        {
            Assert.Null(BarPlace.Find(null, 132, 4, 868, Spans(0, 1000), Spans(), 4));
            Assert.Null(BarPlace.Find(null, 132, 4, 100, Spans(100, 160), Spans(), 4));
            Assert.Null(BarPlace.Find(null, 132, 4, 3, Spans(), Spans(), 4));
        }

        [Fact]
        public void 고른_자리는_언제나_범위_안이고_겹치지_않는다()
        {
            var random = new Random(7);
            for (var round = 0; round < 2000; round++)
            {
                var spans = Spans(Enumerable.Range(0, random.Next(0, 5)).SelectMany(_ => { var left = random.Next(0, 1000); return new[] { left, left + random.Next(20, 250) }; }).ToArray());
                var wanted = random.Next(-50, 1100);
                var x = BarPlace.Find(wanted, 132, 4, 868, spans, Spans(), 4);
                if (x != null)
                {
                    Assert.InRange(x.Value, 4, 868);
                    Assert.All(spans, s => Assert.True(x.Value + 132 + 4 <= s.Key || x.Value >= s.Value + 4));
                }
                // 하나씩 다 놓아 본 결과와 거리가 같아야 한다.
                var start = Math.Max(4, Math.Min(868, wanted));
                var free = Enumerable.Range(4, 865).Where(at => spans.All(s => at + 132 + 4 <= s.Key || at >= s.Value + 4)).Select(at => (int?)Math.Abs(at - start)).Min();
                Assert.Equal(free, x == null ? (int?)null : Math.Abs(x.Value - start));
            }
        }

        [Fact]
        public void 막대는_덮개를_닫아도_되는지를_상태별로_알린다()
        {
            var pc = new Laptop();
            var off = pc.Engine.Snapshot();
            Assert.Equal("꺼짐", off.BarText); Assert.Equal("깨어있기", off.BarDetail);

            pc.Engine.Activate();
            Assert.Equal("켜짐", pc.Engine.Snapshot().BarText); Assert.Equal("덮개 닫아도 유지", pc.Engine.Snapshot().BarDetail);
            pc.Engine.Activate(480);
            Assert.Equal("8시간 남음", pc.Engine.Snapshot().BarText);
            pc.Settings.ShowTime = false;
            Assert.Equal("켜짐", pc.Engine.Snapshot().BarText);

            pc.Engine.SetLidMode(false);
            Assert.Equal("덮개 열어야 유지", pc.Engine.Snapshot().BarDetail);
            pc.Engine.SetTravel(true);
            Assert.Equal("이동 모드", pc.Engine.Snapshot().BarText);
        }

        [Fact]
        public void 옛_설정_파일을_읽어도_막대는_보인다()
        {
            var old = Json.Read<Settings>("{\"Introduced\":true}")!;
            Assert.True(old.ShowBar); Assert.Equal("", old.BarScreen); Assert.Null(old.BarX);
            old.ShowBar = false; old.BarScreen = @"\\.\DISPLAY2"; old.BarX = 120;
            var again = Json.Read<Settings>(Json.Write(old))!;
            Assert.False(again.ShowBar); Assert.Equal(@"\\.\DISPLAY2", again.BarScreen); Assert.Equal(120, again.BarX);
        }
    }
}
