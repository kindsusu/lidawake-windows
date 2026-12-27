using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LidAwake.Core;

namespace LidAwake.Ui
{
    /// <summary>확인·안내·작업 고르기·휴대폰 알림 창. 주인 창 없이 주 모니터 가운데에 뜬다.</summary>
    internal static class Dialogs
    {
        private static readonly List<Sheet> Shown = new List<Sheet>();

        /// <summary>열린 대화상자가 있으면 앞으로 가져오고 true</summary>
        internal static bool Front()
        {
            if (Shown.Count == 0) return false;
            UiNative.Front(Shown[Shown.Count - 1]);
            return true;
        }

        /// <summary>맥과 같이 처음 초점은 취소에 둔다.</summary>
        public static bool Confirm(string title, string text, string action, string cancel = "취소")
        {
            var agreed = false;
            var sheet = new Sheet(title, text, 400);
            sheet.Add(action, true, () => { agreed = true; sheet.Close(); });
            var no = sheet.Add(cancel, false, sheet.Close);
            sheet.Run(no);
            return agreed;
        }

        public static void Alert(string title, string text)
        {
            var sheet = new Sheet(title, text, 380);
            sheet.Run(sheet.Add("확인", true, sheet.Close));
        }

        /// <returns>고른 작업. 취소하면 null</returns>
        public static IReadOnlyList<JobIdentity>? PickJobs(IReadOnlyList<JobIdentity> choices, IReadOnlyList<JobIdentity> selected)
        {
            var picked = new HashSet<JobIdentity>(selected);
            var all = choices.Select(j => new JobChoice(j, picked.Contains(j))).ToList();
            IReadOnlyList<JobIdentity>? result = null;

            var sheet = new Sheet("작업이 끝날 때까지 유지",
                "고른 프로그램이 모두 끝나면 잠자기 방지를 풉니다. 맞춰 둔 타이머는 취소됩니다. "
                + "여러 단계로 도는 작업은 맨 처음 실행한 프로그램을 고르세요.", 460);
            var body = (FrameworkElement)Theme.Load("Jobs");
            var query = (TextBox)body.FindName("Query");
            var hint = (TextBlock)body.FindName("Hint");
            var list = (ListBox)body.FindName("List");
            var empty = (TextBlock)body.FindName("Empty");
            var count = (TextBlock)body.FindName("Count");
            // 낮은 화면(배율 200% 등)에서는 목록을 줄여 버튼이 화면 밖으로 나가지 않게 한다.
            list.Height = Math.Max(110, Math.Min(270, sheet.Room - 320));

            void Tally() => count.Text = Words.Keep(all.Count(c => c.Checked).ToString(CultureInfo.CurrentCulture)
                + "개 선택 · 프로그램 이름과 번호만 봅니다.");
            void Filter()
            {
                var words = query.Text.Trim();
                hint.Visibility = query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                var match = all.Where(c => c.Matches(words)).ToList();
                // 고른 상태는 JobChoice가 가지고 있어 목록에서 빠져도 남는다.
                list.ItemsSource = match;
                empty.Visibility = match.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            foreach (var choice in all) choice.PropertyChanged += (sender, e) => Tally();
            query.TextChanged += (sender, e) => Filter();
            query.PreviewKeyDown += (sender, e) =>
            {
                if (e.Key != Key.Down || list.Items.Count == 0) return;
                e.Handled = true;
                FocusRow(list, 0);
            };
            list.PreviewKeyDown += (sender, e) =>
            {
                if (e.Key == Key.Space && Keyboard.FocusedElement is FrameworkElement row && row.DataContext is JobChoice choice)
                {
                    choice.Checked = !choice.Checked;
                    e.Handled = true;
                }
                else if (e.Key == Key.Up && list.SelectedIndex == 0) { query.Focus(); e.Handled = true; }
            };
            Filter();
            Tally();

            sheet.SetBody(body);
            sheet.Add("연결", true, () =>
            {
                result = all.Where(c => c.Checked).Select(c => c.Job).ToList();
                sheet.Close();
            }).IsDefault = true;
            sheet.Add("취소", false, sheet.Close);
            sheet.Run(query);
            return result;
        }

        private static void FocusRow(ListBox list, int index)
        {
            list.SelectedIndex = index;
            list.ScrollIntoView(list.Items[index]);
            list.UpdateLayout();
            (list.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
        }

        /// <returns>주제 이름. 취소하면 null, 비우고 저장하면 빈 글(휴대폰 알림 끄기)</returns>
        public static string? AskNtfyTopic(string current, Func<string> random)
        {
            string? result = null;
            var sheet = new Sheet("휴대폰 알림(ntfy) 설정",
                "1. 휴대폰에 ntfy 앱을 설치합니다(무료).\n"
                + "2. 앱에서 + 를 눌러 아래 주제 이름을 그대로 구독합니다.\n"
                + "3. 저장한 뒤 '시험 알림 보내기'로 확인합니다.\n\n"
                + "주제 이름을 아는 사람은 누구나 이 알림을 볼 수 있으니 무작위 이름을 그대로 쓰세요. "
                + "알림 문구는 ntfy.sh 서버를 거쳐 전달됩니다. 비우고 저장하면 휴대폰 알림을 끕니다.", 460);

            var box = new TextBox { Text = NtfyTopic.Valid(current) ? current : random(), MaxLength = 200 };
            box.SetResourceReference(FrameworkElement.StyleProperty, "Field");
            AutomationProperties.SetName(box, "주제 이름");
            // 주제 이름은 영문·숫자만 쓴다. 한글 입력 상태로 잘못 치는 일을 막는다.
            InputMethod.SetIsInputMethodEnabled(box, false);
            var again = new Button { Content = "새 무작위 이름", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 4, 12, 4) };
            again.SetResourceReference(FrameworkElement.StyleProperty, "Pill");
            var problem = new TextBlock
            {
                Text = Words.Keep("주제 이름은 영문·숫자·-·_ 로 8~64자여야 합니다."),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Hidden
            };
            problem.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Caution");

            DockPanel.SetDock(problem, Dock.Bottom);
            DockPanel.SetDock(again, Dock.Right);
            var body = new DockPanel();
            body.Children.Add(problem);
            body.Children.Add(again);
            body.Children.Add(box);
            // 화면에서는 버튼이 오른쪽에 있으므로 탭 순서도 입력 칸이 먼저다.
            box.TabIndex = 1;
            again.TabIndex = 2;

            again.Click += (sender, e) => { box.Text = random(); box.Focus(); box.SelectAll(); };
            box.TextChanged += (sender, e) => problem.Visibility = Visibility.Hidden;
            sheet.SetBody(body);
            sheet.Add("저장하고 복사", true, () =>
            {
                var topic = box.Text.Trim();
                if (topic.Length > 0 && !NtfyTopic.Valid(topic))
                {
                    problem.Visibility = Visibility.Visible;
                    AutomationProperties.SetHelpText(box, problem.Text);
                    box.Focus();
                    box.SelectAll();
                    return;
                }
                result = topic;
                sheet.Close();
            }).IsDefault = true;
            sheet.Add("취소", false, sheet.Close);
            sheet.Run(box);

            if (!string.IsNullOrEmpty(result) && !Copy(result!))
                Alert("주제 이름을 복사하지 못했습니다", "설정은 저장합니다. 휴대폰 알림 설정을 다시 열어 주제 이름을 직접 복사해 주세요.");
            return result;
        }

        /// <summary>다른 프로그램이 클립보드를 잡고 있으면 실패할 수 있다.</summary>
        private static bool Copy(string text)
        {
            try { Clipboard.SetDataObject(text, true); return true; }
            catch (ExternalException) { return false; }
        }

        private sealed class JobChoice : INotifyPropertyChanged
        {
            private readonly string number;
            private bool isChecked;

            public JobChoice(JobIdentity job, bool on)
            {
                Job = job;
                isChecked = on;
                number = job.Pid.ToString(CultureInfo.InvariantCulture);
                Label = job.Name + "   ·   번호 " + number;
            }

            public event PropertyChangedEventHandler? PropertyChanged;
            public JobIdentity Job { get; }
            public string Label { get; }
            /// <summary>화면 읽기 프로그램이 읽을 글</summary>
            public string Spoken => isChecked ? Label + ", 선택됨" : Label;
            public bool Checked
            {
                get => isChecked;
                set
                {
                    if (isChecked == value) return;
                    isChecked = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
                }
            }

            public bool Matches(string words) => words.Length == 0 || number.Contains(words)
                || Job.Name.IndexOf(words, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        /// <summary>대화상자 하나. 취소 단추·Esc·Alt+F4는 모두 그냥 닫힌다.</summary>
        private sealed class Sheet : Window
        {
            private readonly Border body;
            private readonly StackPanel buttons;
            private readonly string message;
            private bool moved;

            public Sheet(string title, string text, double width)
            {
                var root = (FrameworkElement)Theme.Load("Dialog");
                Theme.Apply(root);
                body = (Border)root.FindName("Body");
                buttons = (StackPanel)root.FindName("Buttons");
                ((TextBlock)root.FindName("Heading")).Text = Words.Keep(title);
                ((TextBlock)root.FindName("Message")).Text = Words.Keep(text);
                message = text;

                var screen = UiNative.Primary();
                Room = screen.Work.Height / screen.Scale;
                // 양옆 14는 그림자 자리
                root.Width = width + 28;
                root.MaxHeight = Math.Max(240, Room);

                Title = title;
                WindowStyle = WindowStyle.None;
                AllowsTransparency = true;
                Background = Brushes.Transparent;
                ResizeMode = ResizeMode.NoResize;
                SizeToContent = SizeToContent.WidthAndHeight;
                WindowStartupLocation = WindowStartupLocation.Manual;
                ShowInTaskbar = false;
                Topmost = true;
                Content = root;
                MouseLeftButtonDown += (sender, e) =>
                {
                    if (e.ButtonState != MouseButtonState.Pressed) return;
                    moved = true;
                    DragMove();
                };
            }

            /// <summary>주 모니터에서 쓸 수 있는 높이(DIP)</summary>
            public double Room { get; }

            public void SetBody(UIElement content)
            {
                body.Child = content;
                body.Visibility = Visibility.Visible;
            }

            public Button Add(string label, bool primary, Action click)
            {
                var button = new Button
                {
                    Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                    MinWidth = 88, MaxWidth = 210, Padding = new Thickness(14, 4, 14, 4),
                    Margin = new Thickness(buttons.Children.Count == 0 ? 0 : 8, 0, 0, 0)
                };
                if (primary) button.Tag = "primary";
                AutomationProperties.SetName(button, label);
                button.SetResourceReference(StyleProperty, "Pill");
                button.Click += (sender, e) => click();
                buttons.Children.Add(button);
                return button;
            }

            /// <summary>닫힐 때까지 기다린다.</summary>
            public void Run(UIElement first)
            {
                // 초점을 받은 요소에 설명을 붙여야 화면 읽기 프로그램이 본문까지 읽는다.
                AutomationProperties.SetHelpText(first, message);
                Loaded += (sender, e) =>
                {
                    Center();
                    UiNative.Front(this);
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        first.Focus();
                        (first as TextBox)?.SelectAll();
                    }), DispatcherPriority.Input);
                };
                Shown.Add(this);
                Surfaces.Begin();
                try { ShowDialog(); }
                finally
                {
                    Shown.Remove(this);
                    Surfaces.End();
                }
            }

            protected override void OnSourceInitialized(EventArgs e)
            {
                base.OnSourceInitialized(e);
                UiNative.BringToPrimary(new WindowInteropHelper(this).Handle, UiNative.Primary());
            }

            protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
            {
                base.OnRenderSizeChanged(sizeInfo);
                Center();
            }

            protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
            {
                base.OnDpiChanged(oldDpi, newDpi);
                Dispatcher.BeginInvoke(new Action(Center), DispatcherPriority.Loaded);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                if (e.Handled || e.Key != Key.Escape) return;
                e.Handled = true;
                Close();
            }

            /// <summary>주 모니터 가운데에 놓는다. 사용자가 끌어 옮긴 뒤에는 그대로 둔다.</summary>
            private void Center()
            {
                var handle = new WindowInteropHelper(this).Handle;
                if (moved || handle == IntPtr.Zero || ActualWidth < 1) return;
                var screen = UiNative.Primary();
                var scale = UiNative.Scale(handle, screen.Scale);
                UiNative.Move(handle,
                    screen.Work.Left + (int)Math.Round((screen.Work.Width - ActualWidth * scale) / 2),
                    Math.Max(screen.Work.Top, screen.Work.Top + (int)Math.Round((screen.Work.Height - ActualHeight * scale) / 2)));
            }
        }
    }
}
