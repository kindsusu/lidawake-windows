using System;
using System.Collections.Generic;
using System.Linq;

namespace LidAwake.Core
{
    /// <summary>작업 표시줄 안에서 막대를 놓을 가로 자리를 정한다. 단위는 픽셀이고 작업 표시줄의 왼쪽 끝이 0이다.</summary>
    public static class BarPlace
    {
        /// <param name="wanted">놓고 싶은 자리. null이면 오른쪽 끝(시계 쪽)</param>
        /// <param name="taken">다른 프로그램의 막대가 차지한 구간</param>
        /// <param name="gap">다른 막대와 띄울 간격</param>
        /// <returns>놓고 싶은 자리에서 가장 가까운 빈 자리. 없으면 null</returns>
        public static int? Find(int? wanted, int width, int min, int max, IEnumerable<KeyValuePair<int, int>> taken, int gap)
        {
            if (width <= 0 || max < min) return null;
            var spans = taken.Where(s => s.Value > s.Key).ToArray();
            var start = Math.Max(min, Math.Min(max, wanted ?? max));
            // 옆으로 한 칸씩 밀면 붙어 있는 두 막대 사이를 오가다 겹친 자리에 멈출 수 있어, 후보를 모두 놓고 고른다.
            return new[] { start, min, max }
                .Concat(spans.SelectMany(s => new[] { s.Key - width - gap, s.Value + gap }))
                .Where(x => x >= min && x <= max && spans.All(s => x + width + gap <= s.Key || x >= s.Value + gap))
                .OrderBy(x => Math.Abs(x - start)).Select(x => (int?)x).FirstOrDefault();
        }
    }
}
