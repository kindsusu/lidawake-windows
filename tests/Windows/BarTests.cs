using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LidAwake.Core;
using LidAwake.Ui;
using Xunit;

namespace LidAwake.WindowsTests
{
    /// <summary>작업 표시줄 막대. 시험 PC의 진짜 작업 표시줄에 붙여 본다.</summary>
    public class BarTests
    {
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDpiAwarenessContext();
        [DllImport("user32.dll")] private static extern int GetAwarenessFromDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();

        private static readonly (AwakeIcon Icon, string Text, string Detail)[] Looks =
        {
            (AwakeIcon.Moon, "꺼짐", "덮개 닫으면 멈춤"), (AwakeIcon.Sunrise, "켜짐", "덮개 닫아도 유지"), (AwakeIcon.Sunrise, "7시간 59분 남음", "덮개 닫아도 유지"),
            (AwakeIcon.Sun, "45분 남음", "덮개 열어 두세요"), (AwakeIcon.Bag, "이동 모드", "깨어있기 멈춤"), (AwakeIcon.Warning, "45분 남음", "닫으면 멈출 수도"),
            (AwakeIcon.Warning, "켜짐", "덮개 열어 두세요"), (AwakeIcon.Warning, "설정 복구 필요", "안 잠들 수 있음"), (AwakeIcon.Warning, "확인 필요", "켜지지 않음"),
            (AwakeIcon.Warning, "꺼짐", "덮개 설정 모름"), (AwakeIcon.Moon, "꺼짐", "닫아도 안 잠듦"), (AwakeIcon.Sun, "켜짐", "잠자기 방지"),
            (AwakeIcon.Sunrise, "7시간 59분 남음", "덮개 닫아도 유지")
        };

        private static BarLook Look(int i, bool light = false) => BarLook.On(new PanelData
            { Icon = Looks[i].Icon, BarText = Looks[i].Text, BarDetail = Looks[i].Detail, BarWarning = Looks[i].Icon == AwakeIcon.Warning }, light);

        private static IntPtr Bar(Taskbar on)
        {
            for (var window = BarNative.GetWindow(on.Handle, BarNative.FirstChild); window != IntPtr.Zero; window = BarNative.GetWindow(window, BarNative.Next))
                if (BarNative.ProcessOf(window) == BarNative.ProcessOf(IntPtr.Zero) && BarNative.IsWindowVisible(window)) return window;
            return IntPtr.Zero;
        }

        [Fact]
        public void 막대를_상태와_배율과_밝기별로_그린다() => Sta.Run(() =>
        {
            var scales = new[] { 1.0, 1.25, 1.5, 2.0 };
            const int cell = 280, row = 96;
            var sheet = new DrawingVisual();
            using (var canvas = sheet.RenderOpen())
                foreach (var light in new[] { false, true })
                    for (var i = 0; i < Looks.Length; i++)
                        for (var s = 0; s < scales.Length; s++)
                        {
                            var column = (light ? scales.Length : 0) + s;
                            canvas.DrawRectangle(new SolidColorBrush(light ? Color.FromRgb(0xE8, 0xEC, 0xF0) : Color.FromRgb(0x1C, 0x1F, 0x24)), null, new Rect(column * cell, i * row, cell, row));
                            int width = (int)(BarArt.Width * scales[s]), height = (int)(BarArt.Height * scales[s]);
                            var image = BarArt.Draw(Look(i, light), width, height, scales[s], i == 1 ? BarMode.Hover : i == 2 ? BarMode.Dragged : BarMode.Rest);
                            Assert.Equal(width, image.PixelWidth); Assert.Equal(height, image.PixelHeight);
                            var pixels = new byte[width * height * 4];
                            image.CopyPixels(pixels, width * 4, 0);
                            Assert.True(Enumerable.Range(0, width * height).All(p => pixels[p * 4 + 3] != 0));    // 투명한 점은 눌리지 않는다
                            canvas.DrawImage(image, new Rect(column * cell + 6, i * row + (row - height) / 2, width, height));
                        }
            var result = new RenderTargetBitmap(cell * scales.Length * 2, row * Looks.Length, 96, 96, PixelFormats.Pbgra32);
            result.Render(sheet);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(result));
            using (var file = File.Create(Path.Combine(UiTests.Screens, "bar.png"))) png.Save(file);

            // 낮은 작업 표시줄(한 줄): 덮개를 닫으면 안 되는 상태는 남은 시간 대신 그 말을 보인다.
            var low = new[] { 1, 3, 5 }.Select(i => BarArt.Draw(Look(i, true), 132, 30, 1, BarMode.Rest)).ToArray();
            var lows = new DrawingVisual();
            using (var canvas = lows.RenderOpen())
                for (var i = 0; i < low.Length; i++) { canvas.DrawRectangle(Brushes.Gainsboro, null, new Rect(i * 140, 0, 140, 30)); canvas.DrawImage(low[i], new Rect(i * 140 + 4, 0, 132, 30)); }
            var strip = new RenderTargetBitmap(420, 30, 96, 96, PixelFormats.Pbgra32); strip.Render(lows);
            png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(strip));
            using (var file = File.Create(Path.Combine(UiTests.Screens, "bar-low.png"))) png.Save(file);

            foreach (var look in Looks)
            {
                Assert.InRange(BarArt.Line(look.Text, 12, FontWeights.SemiBold, Colors.White, 1000).Width, 1, BarArt.Room);
                Assert.InRange(BarArt.Line(look.Detail, 12, FontWeights.SemiBold, Colors.White, 1000).Width, 1, BarArt.Room);
            }
            Assert.InRange(BarArt.Line("12시간 59분 남음", 12, FontWeights.SemiBold, Colors.White, BarArt.Room).Width, 1, BarArt.Room + 1);
        });

        [Fact]
        public void 진짜_작업_표시줄에_붙고_누르고_끌고_사라지면_다시_붙는다() => Sta.Run(() =>
        {
            var taskbar = Taskbar.All().First(t => t.Primary);
            var clicks = new List<UiNative.Rect>();
            var moves = new List<KeyValuePair<string, int>>();
            var menus = 0;
            using (var bar = new TaskbarBar(Dispatcher.CurrentDispatcher))
            {
                bar.Clicked += clicks.Add;
                bar.MenuRequested += () => menus++;
                bar.Moved += (screen, x) => moves.Add(new KeyValuePair<string, int>(screen, x));

                bar.Set(Look(1), true, "", null);
                Assert.True(Sta.Wait(() => Bar(taskbar) != IntPtr.Zero, 10), "작업 표시줄에 막대가 보이지 않음");
                var window = Bar(taskbar);
                Assert.True(BarNative.GetWindowRect(window, out var area));
                Assert.InRange(area.Left, taskbar.Area.Left, taskbar.Area.Right); Assert.InRange(area.Right, area.Left + 100, taskbar.Area.Right);
                Assert.InRange(area.Top, taskbar.Area.Top, taskbar.Area.Bottom); Assert.InRange(area.Bottom, area.Top + 20, taskbar.Area.Bottom);
                var tray = BarNative.FindWindowEx(taskbar.Handle, IntPtr.Zero, "TrayNotifyWnd", null);
                var end = tray != IntPtr.Zero && BarNative.GetWindowRect(tray, out var trayArea) ? trayArea.Left : taskbar.Area.Right;
                Assert.True(area.Right <= end, "시계 자리를 덮음");
                var icons = Task.Run(() => TaskbarItems.Read(taskbar)).Result.Icons.Select(i => new[] { i.Key + taskbar.Area.Left, i.Value + taskbar.Area.Left }).ToList();
                Assert.NotEmpty(icons);     // 적어도 시작 단추는 있다
                bool Free(int left) => left > taskbar.Area.Left + 8 && left + area.Width + 16 < end && icons.All(i => left + area.Width + 8 <= i[0] || left >= i[1] + 8);
                Assert.True(icons.All(i => area.Right <= i[0] || area.Left >= i[1]), "앱 아이콘을 덮음");
                var step = new[] { -120, 120, -40, 40, 20, -20 }.First(d => Free(area.Left + d));

                var middle = (area.Top + area.Bottom) / 2;
                Assert.True(SetCursorPos(area.Left + 20, middle));
                PostMessage(window, 0x201, new IntPtr(1), IntPtr.Zero); PostMessage(window, 0x202, IntPtr.Zero, IntPtr.Zero);
                Assert.True(Sta.Wait(() => clicks.Count == 1, 5)); Assert.Equal(area.Left, clicks[0].Left); Assert.Empty(moves);
                PostMessage(window, 0x205, IntPtr.Zero, IntPtr.Zero);
                Assert.True(Sta.Wait(() => menus == 1, 5));

                // 빈 곳으로 끈다. 놓은 자리로 옮겨 가고, 누른 것으로 치지 않는다.
                PostMessage(window, 0x201, new IntPtr(1), IntPtr.Zero);
                Sta.Wait(() => false, 1);
                SetCursorPos(area.Left + 20 + step, middle);
                PostMessage(window, 0x200, new IntPtr(1), IntPtr.Zero);
                Sta.Wait(() => false, 1);
                BarNative.GetCursorPos(out var dropped);
                PostMessage(window, 0x202, IntPtr.Zero, IntPtr.Zero);
                Assert.True(Sta.Wait(() => moves.Count == 1, 5)); Assert.Equal(taskbar.Screen, moves[0].Key); Assert.Single(clicks);
                Assert.True(Sta.Wait(() => BarNative.GetWindowRect(Bar(taskbar), out var now) && Math.Abs(now.Left - (area.Left + step)) <= 1, 5), "놓은 자리로 옮기지 않음: " + Numbers());
                string Numbers()
                {
                    BarNative.GetWindowRect(Bar(taskbar), out var now);
                    var others = new List<string>();
                    for (var w = BarNative.GetWindow(taskbar.Handle, BarNative.FirstChild); w != IntPtr.Zero; w = BarNative.GetWindow(w, BarNative.Next))
                        if (BarNative.IsWindowVisible(w) && BarNative.GetWindowRect(w, out var r))
                            others.Add((BarNative.ProcessOf(w) == BarNative.ProcessOf(taskbar.Handle) ? "탐색기 " : BarNative.ProcessOf(w) == BarNative.ProcessOf(IntPtr.Zero) ? "막대 " : "다른 앱 ") + r.Left + "~" + r.Right);
                    var read = Task.Run(() => TaskbarItems.Read(taskbar)).Result;
                    return $"처음 {area.Left}~{area.Right}, 옮길 거리 {step}, 놓은 커서 {dropped.X}(바란 값 {area.Left + 20 + step}), 저장한 자리 {moves[0].Value}, 지금 {now.Left}~{now.Right}, "
                        + $"작업 표시줄 {taskbar.Area.Left}~{taskbar.Area.Right} 높이 {taskbar.Area.Height}, 시계 {end}, 배율 {BarNative.GetDpiForWindow(taskbar.Handle)}, 시스템 배율 {GetDpiForSystem()}, 인식 {GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext())}, "
                        + $"아이콘 {string.Join(" ", icons.Select(i => i[0] + "~" + i[1]))}, 다시 읽은 아이콘 {string.Join(" ", read.Icons.Select(i => i.Key + "~" + i.Value))} 알림 {read.Tray}, 창 {string.Join(", ", others)}";
                }
                bar.Set(Look(1), true, moves[0].Key, moves[0].Value);

                // 탐색기가 다시 시작하면 막대 창도 함께 없어진다.
                PostMessage(window, 0x10, IntPtr.Zero, IntPtr.Zero);
                Assert.True(Sta.Wait(() => Bar(taskbar) != window, 5));
                Assert.True(Sta.Wait(() => Bar(taskbar) != IntPtr.Zero, 10), "사라진 막대를 다시 붙이지 않음");
                Assert.True(BarNative.GetWindowRect(Bar(taskbar), out var back)); Assert.InRange(back.Left, area.Left + step - 1, area.Left + step + 1);

                bar.Set(Look(0), true, @"\\.\DISPLAY99", 50);
                Assert.True(Sta.Wait(() => BarNative.GetWindowRect(Bar(taskbar), out var now) && now.Left == area.Left, 5), "없는 화면을 고르면 주 화면의 처음 자리");
                bar.Set(Look(0), false, "", null);
                Assert.True(Sta.Wait(() => Bar(taskbar) == IntPtr.Zero, 5), "끄면 사라져야 함");
                bar.Set(Look(0), true, "", null);
                Assert.True(Sta.Wait(() => Bar(taskbar) != IntPtr.Zero, 5));
            }
            Assert.Equal(IntPtr.Zero, Bar(taskbar));
        });
    }
}
