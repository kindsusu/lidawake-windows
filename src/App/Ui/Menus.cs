using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace LidAwake.Ui
{
    /// <summary>메뉴 한 줄. 누르면 Action 글자를 그대로 보낸다.</summary>
    internal sealed class MenuEntry
    {
        private MenuEntry(string title) { Title = title; }

        public string Title { get; }
        /// <summary>안내 줄·구분선·하위 메뉴는 null</summary>
        public string? Action { get; private set; }
        public bool Checked { get; private set; }
        public bool Enabled { get; private set; } = true;
        public IReadOnlyList<MenuEntry> Children { get; private set; } = new MenuEntry[0];
        public bool IsSeparator { get; private set; }
        /// <summary>회색으로 보이고 누를 수 없는 안내 줄</summary>
        public bool IsNote { get; private set; }
        public int Indent { get; private set; }

        public static MenuEntry Item(string title, string action, bool on = false, bool enabled = true, int indent = 0) =>
            new MenuEntry(title) { Action = action, Checked = on, Enabled = enabled, Indent = indent };

        public static MenuEntry Note(string title) => new MenuEntry(title) { IsNote = true, Enabled = false };

        public static MenuEntry Separator() => new MenuEntry("") { IsSeparator = true, Enabled = false };

        public static MenuEntry Sub(string title, IEnumerable<MenuEntry> children)
        {
            var list = children.ToArray();
            return new MenuEntry(title) { Children = list, Enabled = list.Length > 0 };
        }
    }

    internal static class Menus
    {
        private static ContextMenu? current;

        /// <param name="anchor">null이면 마우스 위치(트레이 우클릭), 아니면 그 요소의 위나 아래</param>
        public static void Show(IEnumerable<MenuEntry> entries, Action<string> send, UIElement? anchor)
        {
            if (current != null && current.CheckAccess()) current.IsOpen = false;

            var menu = new ContextMenu();
            Theme.Apply(menu);
            menu.SetResourceReference(FrameworkElement.StyleProperty, "Menu");
            foreach (var entry in entries) menu.Items.Add(Build(entry, send));

            Window? helper = null;
            if (anchor != null && PresentationSource.FromVisual(anchor) != null)
            {
                menu.PlacementTarget = anchor;
                menu.Placement = InLowerHalf(anchor) ? PlacementMode.Top : PlacementMode.Bottom;
            }
            else
            {
                // 트레이 메뉴는 앞에 있는 자기 창이 있어야 바깥을 눌렀을 때 닫힌다. 보이지 않는 창을 잠시 앞에 둔다.
                helper = Helper();
                menu.PlacementTarget = helper;
                menu.Placement = PlacementMode.MousePoint;
                helper.Deactivated += (sender, e) => menu.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (menu.IsOpen && UiNative.AnotherAppInFront()) menu.IsOpen = false;
                }), DispatcherPriority.Background);
            }

            var finished = false;
            void Finish()
            {
                if (finished) return;
                finished = true;
                if (ReferenceEquals(current, menu)) current = null;
                helper?.Close();
                Surfaces.End();
            }

            menu.Closed += (sender, e) => Finish();
            current = menu;
            Surfaces.Begin();
            menu.IsOpen = true;
            if (!menu.IsOpen) Finish();
        }

        private static Window Helper()
        {
            var window = new Window
            {
                Title = "깨어있기 메뉴", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, Width = 1, Height = 1,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0
            };
            var handle = new WindowInteropHelper(window).EnsureHandle();
            UiNative.HideFromSwitcher(handle);
            // 마우스가 있는 모니터의 배율로 메뉴가 그려지게 한다.
            UiNative.MoveToCursor(handle);
            window.Show();
            UiNative.Front(window);
            return window;
        }

        private static bool InLowerHalf(UIElement anchor)
        {
            var screen = UiNative.Primary();
            return anchor.PointToScreen(new Point(0, 0)).Y > screen.Work.Top + screen.Work.Height / 2.0;
        }

        private static Control Build(MenuEntry entry, Action<string> send)
        {
            if (entry.IsSeparator)
            {
                var line = new Separator();
                line.SetResourceReference(FrameworkElement.StyleProperty, "MenuLine");
                return line;
            }

            // 글자를 그대로 넣으면 밑줄(_)이 단축 글자로 바뀐다. 프로그램 이름에 밑줄이 있을 수 있어 TextBlock으로 넣는다.
            var item = new MenuItem
            {
                Header = new TextBlock
                {
                    Text = entry.Title, TextWrapping = TextWrapping.Wrap, MaxWidth = 320, Margin = new Thickness(16 * entry.Indent, 0, 0, 0)
                },
                IsChecked = entry.Checked,
                IsEnabled = entry.Enabled && !entry.IsNote
            };
            AutomationProperties.SetName(item, entry.Checked ? entry.Title + ", 선택됨" : entry.Title);
            item.SetResourceReference(FrameworkElement.StyleProperty, entry.IsNote ? "MenuNote" : "MenuEntry");
            foreach (var child in entry.Children) item.Items.Add(Build(child, send));

            var action = entry.Action;
            if (action != null)
                item.Click += (sender, e) =>
                {
                    e.Handled = true;
                    // 메뉴가 완전히 닫힌 뒤에 보낸다. 바로 대화상자를 열면 메뉴가 화면에 남는다.
                    item.Dispatcher.BeginInvoke(new Action(() => send(action)), DispatcherPriority.Background);
                };
            return item;
        }
    }
}
