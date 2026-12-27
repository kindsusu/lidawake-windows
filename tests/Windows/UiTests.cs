using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LidAwake.Core;
using LidAwake.Ui;
using Xunit;

namespace LidAwake.WindowsTests
{
    /// <summary>화면을 실제로 그려 본다. 그림은 TestResults/screens에 남겨 사람이 확인한다.</summary>
    public class UiTests
    {
        internal static readonly string Screens = Folder();

        private static string Folder()
        {
            var at = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (at.Parent != null && !File.Exists(Path.Combine(at.FullName, "build.ps1"))) at = at.Parent;
            return Directory.CreateDirectory(Path.Combine(at.FullName, "TestResults", "screens")).FullName;
        }

        internal static PanelData Scene(string name)
        {
            var d = new PanelData
            {
                Title = "덮개 닫아도 유지", Detail = "Windows 덮개 설정 확인됨", Icon = AwakeIcon.Sunrise, Active = true, Mode = SessionMode.Manual, Profile = "개발",
                ProfileSummaries = AwakeProfile.Names.ToDictionary(n => n, n => AwakeProfile.Default(n)!.Summary),
                Estimate = "충전기 연결 중", Today = "유지 1시간 25분 · 배터리 3%p 소모", Protection = "20% 미만이면 끔 · 발열 지원 안 됨",
                ProtectionDetail = "배터리가 20% 아래로 내려가면 깨어있기를 끕니다.\n발열 보호는 이 노트북에서 쓸 수 없습니다.",
                History = Enumerable.Range(0, 50).Select(i => $"12.27 {9 + i / 6:00}:{i % 6 * 10:00}  " + new[] { "직접 켜기", "타이머 종료 10분 전", "연결한 작업 모두 완료", "자동 켜기", "시간 종료" }[i % 5]).ToArray()
            };
            switch (name)
            {
                case "timer": d.Mode = SessionMode.Timer; d.TimeLeft = "10분"; d.EndLabel = "16:30 종료 예정 · 곧 종료됩니다"; break;
                case "long": d.Mode = SessionMode.Timer; d.TimeLeft = "7시간 59분"; d.EndLabel = "12월 28일 06:30 종료 예정"; d.Display = true; break;
                case "jobs": d.Mode = SessionMode.Jobs; d.Jobs = new[] { "ffmpeg · 3211", "python · 4079", "아주-긴-이름의-빌드-도구-프로세스-이름-예시입니다 · 40790" }; break;
                case "auto": d.Mode = SessionMode.Auto; d.AutoReason = "Codex (ChatGPT), Claude 실행 중"; d.Estimate = "20%까지 약 1시간 43분";
                    d.Caution = "배터리로 쓰는 동안에는 Windows가 작업을 멈출 수 있습니다. 중요한 작업은 충전기를 연결하세요."; break;
                case "open": d.Title = "덮개를 열어 둔 동안만 유지"; d.Detail = "충전기를 연결해야 덮개 유지"; d.Icon = AwakeIcon.Sun; d.Warning = true; break;
                case "blocked": d.Title = "덮개를 열어 둔 동안만 유지"; d.Detail = "회사 정책 때문에 덮개 설정을 바꿀 수 없음"; d.Icon = AwakeIcon.Warning; d.Warning = true; break;
                case "travel": d.Active = false; d.Mode = SessionMode.Off; d.Travel = true; d.Warning = true; d.Title = "이동 모드"; d.Detail = "이 앱의 잠자기 방지 해제됨"; d.Icon = AwakeIcon.Bag;
                    d.OtherAwake = "다른 앱이 잠자기를 막고 있습니다."; break;
                case "recovery": d.Active = false; d.Mode = SessionMode.Off; d.NeedsRecovery = true; d.Warning = true; d.Title = "설정 복구 필요"; d.Detail = "덮개 설정이 되돌아왔는지 확인하지 못함"; d.Icon = AwakeIcon.Warning; break;
                case "off": d.Active = false; d.Mode = SessionMode.Off; d.Title = "깨어있기 꺼짐"; d.Detail = "잠자기 방지 해제됨"; d.Icon = AwakeIcon.Moon; d.Estimate = "켜면 예상 시간 측정";
                    d.AutoReason = "15:02에 꺼짐 · 시간 종료"; d.Profile = "사용자 설정"; d.History = new string[0]; break;
            }
            return d;
        }

        /// <summary>창을 띄우지 않고 배치한다. 시험 PC의 초점이나 해상도에 결과가 흔들리지 않게 한다.</summary>
        private static void Arrange(FrameworkElement root)
        {
            // 창에 붙지 않은 화면은 값 연결이 다음 차례로 미뤄져 있어 먼저 처리한다.
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            root.Measure(new Size(root.Width, root.Height));
            root.Arrange(new Rect(0, 0, root.Width, root.Height));
            root.UpdateLayout();
        }

        private static bool Shown(DependencyObject? item)
        {
            for (; item != null; item = VisualTreeHelper.GetParent(item)) if (item is UIElement { Visibility: not Visibility.Visible }) return false;
            return true;
        }

        private static void Save(FrameworkElement root, string name, double scale = 1.5)
        {
            if (PresentationSource.FromVisual(root) == null) Arrange(root); else root.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(BrokenWords(root) == "", $"{name}: 낱말 가운데서 줄이 바뀜 → {BrokenWords(root)}");
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * scale), (int)Math.Ceiling(root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(Screens, name + ".png"))) png.Save(file);
        }

        /// <summary>한글 낱말 가운데서 줄이 바뀐 곳을 찾는다.</summary>
        private static string BrokenWords(DependencyObject root)
        {
            var found = new List<string>();
            foreach (var block in All<TextBlock>(root).Where(b => Shown(b) && b.TextWrapping == TextWrapping.Wrap))
            {
                var last = ' ';
                var line = "";
                double? top = null;
                for (var at = block.ContentStart.GetInsertionPosition(LogicalDirection.Forward); at != null;)
                {
                    var next = at.GetNextInsertionPosition(LogicalDirection.Forward);
                    if (next == null) break;
                    var piece = new TextRange(at, next).Text.Replace("\u2060", "");
                    if (piece.Length > 0)
                    {
                        var y = at.GetCharacterRect(LogicalDirection.Forward).Top;
                        if (top != null && y > top + 4)
                        {
                            if (!char.IsWhiteSpace(last) && last != '-' && (Words.Hangul(last) || Words.Hangul(piece[0]))) found.Add(line + "/" + piece);
                            line = "";
                        }
                        top = y;
                        line += piece;
                        last = piece[piece.Length - 1];
                    }
                    at = next;
                }
            }
            return string.Join(", ", found);
        }

        [Fact]
        public void 줄바꿈을_막는_문자는_보이지도_자리를_차지하지도_않는다() => Sta.Run(() =>
        {
            Assert.Equal("a b", Words.Keep("a b"));
            Assert.Equal("유\u2060지 중", Words.Keep("유지 중"));
            foreach (var font in new[] { "Malgun Gothic", "Segoe UI, Malgun Gothic" })
            {
                double Wide(string text) => new FormattedText(text, System.Globalization.CultureInfo.GetCultureInfo("ko-KR"), FlowDirection.LeftToRight,
                    new Typeface(font), 13, Brushes.Black, 1).WidthIncludingTrailingWhitespace;
                const string sample = "덮개를 닫아도 계속 실행합니다.";
                Assert.Equal(Wide(sample), Wide(Words.Keep(sample)), 1);
            }
        });

        private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T found) yield return found;
                foreach (var inner in All<T>(child)) yield return inner;
            }
        }

        private static IEnumerable<FrameworkElement> Roots() => PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(s => s.CheckAccess()).Select(s => s.RootVisual).OfType<FrameworkElement>();

        [Theory]
        [InlineData("Light")]
        [InlineData("Dark")]
        [InlineData("Contrast")]
        public void 패널의_모든_상태를_그린다(string look) => Sta.Run(() =>
        {
            Theme.Forced = (Theme.Look)Enum.Parse(typeof(Theme.Look), look);
            try
            {
                var panel = new PanelWindow(_ => { });
                foreach (var scene in new[] { "timer", "long", "jobs", "auto", "open", "blocked", "travel", "recovery", "off" })
                {
                    panel.Update(Scene(scene)); panel.ShowPage("home");
                    Save(panel.Root, $"panel-{look}-{scene}");
                }
                foreach (var page in new[] { "history", "profiles", "jobs", "protection" })
                {
                    panel.Update(Scene(page == "jobs" ? "jobs" : "auto")); panel.ShowPage(page);
                    Save(panel.Root, $"panel-{look}-page-{page}");
                }
                panel.Update(Scene("off")); panel.ShowPage("history"); Save(panel.Root, $"panel-{look}-page-history-empty");
            }
            finally { Theme.Forced = null; }
        });

        [Fact]
        public void 패널의_단추는_이름이_있고_정해진_동작만_보낸다() => Sta.Run(() =>
        {
            var sent = new List<string>();
            var panel = new PanelWindow(sent.Add);
            var known = new[] { "power", "display", "travel", "recover", "jobs", "more", "settings", "smart", "hotkeys", "extend", "time", "profile" };
            var views = new[] { "timer", "jobs", "auto", "travel", "recovery", "off" }.Select(s => (Scene: s, Page: "home"))
                .Concat(new[] { "history", "profiles", "jobs", "protection" }.Select(p => (Scene: "jobs", Page: p)));
            foreach (var view in views)
            {
                // 누르면 화면이 바뀔 수 있어, 단추 하나마다 같은 화면을 다시 열고 그 순서의 단추를 누른다.
                for (var i = 0; ; i++)
                {
                    panel.Update(Scene(view.Scene)); panel.ShowPage(view.Page); Arrange(panel.Root);
                    var buttons = All<ButtonBase>(panel.Root).Where(b => Shown(b) && b.IsEnabled && !(b is RepeatButton)).ToList();
                    if (i >= buttons.Count) break;
                    var peer = UIElementAutomationPeer.CreatePeerForElement(buttons[i]);
                    Assert.False(string.IsNullOrWhiteSpace(peer?.GetName()), $"{view}: 이름 없는 단추 {buttons[i].Name}");
                    if (peer!.GetPattern(PatternInterface.Invoke) is IInvokeProvider press) press.Invoke();
                    else ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }
            }
            Assert.All(sent, a => Assert.Contains(a.Split(':')[0], known));
            foreach (var needed in new[] { "power", "travel", "jobs", "settings", "more", "time:30", "time:60", "time:120", "time:0", "extend:15", "extend:30", "recover", "profile:개발" })
                Assert.Contains(needed, sent);
        });

        /// <summary>대화상자가 뜨면 그린 뒤 단추를 눌러 닫는다.</summary>
        private static T Answer<T>(string name, string button, Func<T> show)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            timer.Tick += (_, __) =>
            {
                var window = Roots().OfType<Window>().FirstOrDefault(w => w.IsVisible && w.ActualHeight > 60);
                if (window == null) return;
                timer.Stop();
                Save((FrameworkElement)window.Content, name);
                var press = All<Button>(window).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == button);
                press.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            };
            timer.Start();
            try { return show(); } finally { timer.Stop(); }
        }

        [Theory]
        [InlineData("Light")]
        [InlineData("Dark")]
        public void 대화상자를_그리고_답을_돌려받는다(string look) => Sta.Run(() =>
        {
            Theme.Forced = (Theme.Look)Enum.Parse(typeof(Theme.Look), look);
            try
            {
                const string text = "켜져 있는 동안 Windows 전원 설정의 '덮개를 닫을 때' 동작을 '아무 것도 안 함'으로 바꾸고, 끄면 원래 값으로 되돌립니다.\n\n설정에서 언제든 바꿀 수 있습니다.";
                Assert.True(Answer($"dialog-{look}-confirm", "계속 실행", () => Dialogs.Confirm("덮개를 닫아도 계속 실행할까요?", text, "계속 실행", "원래 설정대로")));
                Assert.False(Answer($"dialog-{look}-cancel", "취소", () => Dialogs.Confirm("이동 모드를 시작할까요?", text, "이동 모드 시작")));
                Answer($"dialog-{look}-alert", "확인", () => { Dialogs.Alert("보호 기능 작동 중", "배터리 20% 미만 상태가 해제된 후 다시 켜세요."); return 0; });
                var jobs = Enumerable.Range(1, 40).Select(i => new JobIdentity(1000 + i, i % 3 == 0 ? "python" : "ffmpeg", i)).ToList();
                Assert.Equal(new[] { jobs[1] }, Answer($"dialog-{look}-jobs", "연결", () => Dialogs.PickJobs(jobs, new[] { jobs[1] })));
                Assert.Null(Answer($"dialog-{look}-jobs-cancel", "취소", () => Dialogs.PickJobs(jobs, new[] { jobs[1] })));
                Assert.Equal("lidawake-example", Answer($"dialog-{look}-ntfy", "저장하고 복사", () => Dialogs.AskNtfyTopic("", () => "lidawake-example")));
                Assert.Null(Answer($"dialog-{look}-ntfy-cancel", "취소", () => Dialogs.AskNtfyTopic("", () => "lidawake-example")));
            }
            finally { Theme.Forced = null; }
        });

        [Theory]
        [InlineData("Light")]
        [InlineData("Dark")]
        public void 설정_메뉴를_그리고_누른_동작을_보낸다(string look) => Sta.Run(() =>
        {
            Theme.Forced = (Theme.Look)Enum.Parse(typeof(Theme.Look), look);
            try
            {
                var sent = new List<string>();
                Menus.Show(new[]
                {
                    MenuEntry.Note("깨어있기 꺼짐 · 잠자기 방지 해제됨"), MenuEntry.Item("덮개 닫아도 계속 실행", "toggle:lid", true),
                    MenuEntry.Item("충전기 연결 중에만 (분리 시 덮개 유지 해제)", "toggle:onlyac", false, true, 1), MenuEntry.Item("고를 수 없는 줄", "toggle:heat", false, false),
                    MenuEntry.Separator(), MenuEntry.Sub("알림", new[] { MenuEntry.Item("전체 알림", "toggle:warn", true) }), MenuEntry.Item("my_app_name", "quit")
                }, sent.Add, null);
                var menu = new Func<ContextMenu?>(() => Roots().SelectMany(r => new[] { r }.Concat(All<FrameworkElement>(r))).OfType<ContextMenu>().FirstOrDefault());
                Assert.True(Sta.Wait(() => menu() != null && menu()!.ActualHeight > 100, 5));
                Save(menu()!, $"menu-{look}");
                var items = menu()!.Items.OfType<MenuItem>().ToList();
                Assert.False(items[0].IsEnabled); Assert.True(items[1].IsChecked); Assert.False(items[3].IsEnabled);
                items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.True(Sta.Wait(() => sent.Count > 0, 5)); Assert.Equal(new[] { "toggle:lid" }, sent);
                menu()!.IsOpen = false;
            }
            finally { Theme.Forced = null; }
        });

        [Fact]
        public void 트레이_아이콘을_크기와_밝기별로_그린다() => Sta.Run(() =>
        {
            var sizes = new[] { 16, 20, 24, 32 };
            var looks = Enum.GetValues(typeof(AwakeIcon)).Cast<AwakeIcon>().Select(i => (Icon: i, Text: ""))
                .Concat(new[] { "5", "45", "99", "2h", "8h" }.Select(t => (Icon: AwakeIcon.Sunrise, Text: t))).ToList();
            const int cell = 40;
            var sheet = new DrawingVisual();
            using (var canvas = sheet.RenderOpen())
            {
                foreach (var light in new[] { false, true })
                    for (var s = 0; s < sizes.Length; s++)
                    {
                        var top = ((light ? sizes.Length : 0) + s) * cell;
                        canvas.DrawRectangle(new SolidColorBrush(light ? Color.FromRgb(0xEE, 0xEE, 0xEE) : Color.FromRgb(0x20, 0x20, 0x20)), null, new Rect(0, top, looks.Count * cell, cell));
                        for (var i = 0; i < looks.Count; i++)
                            using (var icon = TrayArt.Render(looks[i].Icon, looks[i].Text, sizes[s], light))
                            {
                                Assert.Equal(sizes[s], icon.Width); Assert.Equal(sizes[s], icon.Height);
                                using (var bitmap = icon.ToBitmap())
                                {
                                    var inked = 0;
                                    for (var x = 0; x < bitmap.Width; x++) for (var y = 0; y < bitmap.Height; y++) if (bitmap.GetPixel(x, y).A > 128) inked++;
                                    Assert.InRange(inked, sizes[s] * sizes[s] / 12, sizes[s] * sizes[s] * 3 / 4);
                                }
                                var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                                canvas.DrawImage(image, new Rect(i * cell + (cell - sizes[s]) / 2, top + (cell - sizes[s]) / 2, sizes[s], sizes[s]));
                            }
                    }
            }
            var result = new RenderTargetBitmap(looks.Count * cell, sizes.Length * 2 * cell, 96, 96, PixelFormats.Pbgra32);
            result.Render(sheet);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(result));
            using (var file = File.Create(Path.Combine(Screens, "tray.png"))) png.Save(file);
        });
    }
}
