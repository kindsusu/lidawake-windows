using System;
using System.Collections.Generic;
using System.Linq;

namespace LidAwake.Core
{
    /// <summary>작업 표시줄 안에서 막대를 놓을 가로 자리를 정한다. 단위는 픽셀이고 작업 표시줄의 왼쪽 끝이 0이다.</summary>
    public static class BarPlace
    {
        /// <param name="wanted">사용자가 놓은 자리. null이면 시계 쪽 끝, 앱 아이콘 때문에 자리가 없으면 왼쪽 끝</param>
        /// <param name="bars">다른 프로그램의 막대가 차지한 구간</param>
        /// <param name="icons">시작 단추·검색·앱 아이콘이 차지한 구간</param>
        /// <param name="gap">옆과 띄울 간격</param>
        /// <returns>빈 자리의 왼쪽 끝. 없으면 null</returns>
        public static int? Find(int? wanted, int width, int min, int max, IEnumerable<KeyValuePair<int, int>> bars, IEnumerable<KeyValuePair<int, int>> icons, int gap)
        {
            if (width <= 0 || max < min) return null;
            var shown = icons.Where(s => s.Value > s.Key && s.Key < max + width).ToArray();
            var taken = bars.Where(s => s.Value > s.Key).Concat(shown).ToArray();
            if (wanted != null) return Nearest(Math.Max(min, Math.Min(max, wanted.Value)), min);
            // 앱을 열 때마다 아이콘 사이를 옮겨 다니지 않게, 아이콘 오른쪽에 자리가 없으면 바로 왼쪽 끝으로 간다.
            var after = shown.Length == 0 ? min : Math.Max(min, shown.Max(s => s.Value) + gap);
            return Nearest(max, after) ?? Nearest(min, min);

            // 옆으로 한 칸씩 밀면 붙어 있는 두 막대 사이를 오가다 겹친 자리에 멈출 수 있어, 후보를 모두 놓고 고른다.
            int? Nearest(int start, int from) => new[] { start, from, max }
                .Concat(taken.SelectMany(s => new[] { s.Key - width - gap, s.Value + gap }))
                .Where(x => x >= from && x <= max && taken.All(s => x + width + gap <= s.Key || x >= s.Value + gap))
                .OrderBy(x => Math.Abs(x - start)).Select(x => (int?)x).FirstOrDefault();
        }
    }
}
