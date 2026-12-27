using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Automation;

namespace LidAwake.Ui
{
    /// <summary>
    /// 작업 표시줄에 놓인 단추(시작·검색·앱 아이콘)의 자리. 막대가 아이콘을 덮지 않게 할 때만 쓴다.
    /// 화면 읽기 프로그램과 같은 길로 자리와 종류만 읽고 이름은 읽지 않는다.
    /// </summary>
    internal sealed class TaskbarItems
    {
        private static readonly Condition Pressable = new OrCondition(
            new[] { ControlType.Button, ControlType.SplitButton, ControlType.MenuItem, ControlType.ListItem, ControlType.Edit }
                .Select(t => (Condition)new PropertyCondition(AutomationElement.ControlTypeProperty, t)).ToArray());

        public static readonly TaskbarItems Unknown = new TaskbarItems();

        /// <summary>작업 표시줄 왼쪽 끝에서의 구간(픽셀)</summary>
        public IReadOnlyList<KeyValuePair<int, int>> Icons { get; private set; } = new KeyValuePair<int, int>[0];
        /// <summary>시계와 알림 영역이 시작하는 곳. Windows 10처럼 구별할 수 없으면 null</summary>
        public int? Tray { get; private set; }

        /// <summary>
        /// 탐색기에 물어보므로 오래 걸릴 수 있다. 막대도 작업 표시줄의 일부라 함께 질문을 받는다.
        /// 막대 스레드에서 부르면 서로 기다리다 멈추므로 반드시 다른 스레드에서 부른다.
        /// </summary>
        public static TaskbarItems Read(Taskbar on)
        {
            try
            {
                var root = AutomationElement.FromHandle(on.Handle);
                var ask = new CacheRequest { AutomationElementMode = AutomationElementMode.None };
                ask.Add(AutomationElement.BoundingRectangleProperty);
                ask.Add(AutomationElement.ClassNameProperty);
                var icons = new List<KeyValuePair<int, int>>();
                int? tray = null;
                using (ask.Activate())
                    foreach (AutomationElement item in root.FindAll(TreeScope.Descendants, Pressable))
                    {
                        var area = item.Cached.BoundingRectangle;
                        if (area.IsEmpty || double.IsInfinity(area.Width) || area.Width < 1 || area.Height < 1 || area.Width > on.Area.Width / 2.0) continue;
                        int left = (int)Math.Floor(area.Left) - on.Area.Left, right = (int)Math.Ceiling(area.Right) - on.Area.Left;
                        if ((item.Cached.ClassName ?? "").StartsWith("SystemTray.", StringComparison.Ordinal)) tray = Math.Min(tray ?? left, left);
                        else icons.Add(new KeyValuePair<int, int>(left, right));
                    }
                return new TaskbarItems { Icons = icons, Tray = tray };
            }
            // 탐색기가 막 다시 시작하는 중이면 어떤 오류든 날 수 있다. 아이콘 자리를 모르는 채로 막대를 놓는다.
            catch (Exception) { return Unknown; }
        }
    }
}
