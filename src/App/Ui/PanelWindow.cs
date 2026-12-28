using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LidAwake.Core;

namespace LidAwake.Ui
{
    /// <summary>
    /// 앱의 상태만 보여 주는 스위치. 눌러도 스스로 바뀌지 않고 명령만 보내므로, 앱이 거절하면 원래 자리에 그대로 있다.
    /// 화면 읽기 프로그램의 전환(Toggle) 요청도 명령으로 보낸다. 기본 ToggleButton은 이때 모양만 바꾸고 명령을 실행하지 않는다.
    /// </summary>
    internal sealed class SwitchButton : ToggleButton
    {
        private bool clicking;

        protected override void OnClick()
        {
            clicking = true;
            try { base.OnClick(); }
            finally { clicking = false; }
        }

        protected override void OnToggle()
        {
            if (!clicking) Dispatcher.BeginInvoke(new Action(OnClick), DispatcherPriority.Input);
        }
    }

    /// <summary>작업 표시줄 막대나 알림 영역 아이콘 옆에 뜨는 패널. 전원 설정은 직접 바꾸지 않고 누른 일을 글자로 보낸다.</summary>
    internal sealed class PanelWindow : Window
    {
        /// <summary>그림자 자리(사방 12)를 더한 크기. 보이는 판은 360×540이고, 그림자 자리가 화면 가장자리와의 간격이 된다.</summary>
        private const double FullWidth = 384, FullHeight = 564;
        /// <summary>작업 표시줄이 자동으로 숨는 화면에서 비워 두는 높이</summary>
        private const double HiddenTaskbar = 48;
        /// <summary>막대나 알림 영역 아이콘을 누르면 패널이 먼저 초점을 잃고 닫힌다. 누르기 직전 이 시간 안에 닫힌 것까지 같은 누름으로 본다.</summary>
        private const int SameClick = 250;

        private readonly PanelModel model;
        private readonly Button back, footer, settings, more, profilesRow, protectionRow, jobsHeading;
        private bool open, placing;
        private int? lostFocusAt;
        private UiNative.Rect? beside;

        public PanelWindow(Action<string> send)
        {
            model = new PanelModel(send, Go);
            Root = (FrameworkElement)Theme.Load("Panel");
            Theme.Apply(Root);
            back = Find<Button>("Back");
            footer = Find<Button>("Footer");
            settings = Find<Button>("Settings");
            more = Find<Button>("More");
            profilesRow = Find<Button>("ProfilesRow");
            protectionRow = Find<Button>("ProtectionRow");
            jobsHeading = Find<Button>("JobsHeading");
            Find<Control>("TravelArt").Tag = StateArt.For(AwakeIcon.Bag);
            Find<Image>("AppIcon").Source = AppIcon();
            AddSwitch("PowerHost", "깨어있기", nameof(PanelModel.Active), "power", 32);
            AddSwitch("DisplayHost", "화면도 켜 두기", nameof(PanelModel.Display), "display", 38);
            AddSwitch("SmartHost", "스마트 자동 감지", nameof(PanelModel.Smart), "smart", 38);
            AddSwitch("HotkeysHost", "전역 단축키", nameof(PanelModel.Hotkeys), "hotkeys", 38);
            Root.DataContext = model;

            Title = "깨어있기";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ShowInTaskbar = false;
            Topmost = true;
            Width = FullWidth;
            Height = FullHeight;
            Content = Root;
            Surfaces.Emptied += () => Dispatcher.BeginInvoke(new Action(CheckFocus), DispatcherPriority.Background);
        }

        /// <summary>창을 띄우지 않고도 그릴 수 있는 맨 위 요소</summary>
        internal FrameworkElement Root { get; }

        public UIElement? SettingsAnchor => open && settings.IsVisible ? settings : null;

        public UIElement? MoreAnchor => open && more.IsVisible ? more : null;

        /// <summary>내용만 바꾼다. 보고 있던 화면과 초점은 그대로 둔다.</summary>
        public void Update(PanelData data) => model.Set(data);

        /// <param name="pressedAt">마우스를 누른 때(Environment.TickCount와 같은 시계). 뗀 때와 비교하면 길게 누르거나 PC가 느릴 때 닫힌 패널이 다시 열린다.</param>
        /// <param name="from">누른 막대의 화면 자리. null이면 주 모니터의 알림 영역 옆에 연다.</param>
        public void Toggle(int pressedAt, UiNative.Rect? from = null)
        {
            if (Dialogs.Front()) return;
            if (open) { Dismiss(); return; }
            var lost = lostFocusAt;
            lostFocusAt = null;
            if (lost != null && unchecked(lost.Value - pressedAt) > -SameClick) return;
            Open(from);
        }

        public void Open(UiNative.Rect? from = null)
        {
            // 대화상자가 떠 있는 동안에는 패널을 누를 수 없으므로 그 대화상자를 보여 준다.
            if (Dialogs.Front()) return;
            if (!open)
            {
                open = true;
                beside = from;
                Place();
                Show();
                Place();
                Focus();
            }
            UiNative.Front(this);
        }

        internal void ShowPage(string page)
        {
            switch (page)
            {
                case PanelModel.HistoryPage: Find<ScrollViewer>("HistoryPage").ScrollToTop(); break;
                case PanelModel.ProfilesPage: Find<ScrollViewer>("ProfilesPage").ScrollToTop(); break;
                case PanelModel.JobsPage: Find<ScrollViewer>("JobsPage").ScrollToTop(); break;
                case PanelModel.ProtectionPage: Find<ScrollViewer>("ProtectionPage").ScrollToTop(); break;
                default: page = PanelModel.Home; break;
            }
            model.Page = page;
        }

        /// <summary>화면을 옮기고 초점도 따라가게 한다. 돌아올 때는 들어갔던 줄로 간다.</summary>
        private void Go(string page)
        {
            var from = model.Page;
            ShowPage(page);
            if (!IsActive || model.Page == from) return;
            var target = model.IsSub ? back : from == PanelModel.ProfilesPage ? profilesRow
                : from == PanelModel.ProtectionPage ? protectionRow : from == PanelModel.JobsPage ? jobsHeading : footer;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (target.IsVisible) target.Focus();
                else footer.Focus();
            }), DispatcherPriority.Input);
        }

        private void Dismiss()
        {
            if (!open) return;
            open = false;
            Hide();
            ShowPage(PanelModel.Home);
            Find<ScrollViewer>("HomePage").ScrollToTop();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            UiNative.HideFromSwitcher(new WindowInteropHelper(this).Handle);
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);
            if (!open || Surfaces.Busy) return;
            lostFocusAt = Environment.TickCount;
            Dismiss();
        }

        /// <summary>메뉴나 대화상자가 닫힌 뒤, 그 사이 다른 프로그램으로 옮겨 갔으면 닫고 아니면 다시 앞에 둔다.</summary>
        private void CheckFocus()
        {
            if (!open || IsActive || Surfaces.Busy) return;
            if (!UiNative.AnotherAppInFront()) { Activate(); return; }
            lostFocusAt = Environment.TickCount;
            Dismiss();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var backward = key == Key.BrowserBack || key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt;
            if (key != Key.Escape && !backward) return;
            if (model.IsSub) { Go(PanelModel.Home); e.Handled = true; }
            else if (key == Key.Escape) { Dismiss(); e.Handled = true; }
        }

        /// <summary>Alt+F4로 닫아도 창은 남겨 다시 열 수 있게 한다. 앱을 끝낼 때는 WPF가 이 취소를 무시한다.</summary>
        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            e.Cancel = true;
            Dismiss();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (open && !placing) Dispatcher.BeginInvoke(new Action(() => { if (open) Place(); }), DispatcherPriority.Loaded);
        }

        /// <summary>누른 막대 위(작업 표시줄이 위에 있으면 아래), 없으면 주 모니터의 알림 영역 옆에 놓는다.</summary>
        private void Place()
        {
            placing = true;
            try
            {
                var handle = new WindowInteropHelper(this).EnsureHandle();
                var screen = beside == null ? UiNative.Primary() : UiNative.At(beside.Value);
                UiNative.BringTo(handle, screen);
                var scale = UiNative.Scale(handle, screen.Scale);
                // 자동 숨김 작업 표시줄은 누르는 순간 나타나 패널을 덮는다.
                var bottom = screen.Work.Bottom - (screen.Taskbar == UiNative.Edge.None ? (int)Math.Round(HiddenTaskbar * scale) : 0);

                // 배율이 높거나 화면이 낮으면 높이를 줄인다. 넘친 내용은 스크롤된다.
                var height = Math.Min(FullHeight, Math.Floor((bottom - screen.Work.Top) / scale));
                Root.Height = height;
                Height = height;
                var width = (int)Math.Round(FullWidth * scale);
                var x = screen.Taskbar == UiNative.Edge.Left ? screen.Work.Left : screen.Work.Right - width;
                if (beside != null) x = Math.Max(screen.Work.Left, Math.Min(x, (beside.Value.Left + beside.Value.Right - width) / 2));
                var y = screen.Taskbar == UiNative.Edge.Top ? screen.Work.Top : bottom - (int)Math.Round(height * scale);
                UiNative.Move(handle, x, y);
            }
            finally { placing = false; }
        }

        /// <summary>XAML에 적어 둔 그림과 이름을 스위치 안으로 옮긴다. XAML에서는 이 앱의 형식을 쓸 수 없어 코드로 만든다.</summary>
        private void AddSwitch(string host, string label, string property, string action, double height)
        {
            var place = Find<Border>(host);
            var content = place.Child;
            place.Child = null;
            var button = new SwitchButton { Content = content, MinHeight = height, CommandParameter = action };
            AutomationProperties.SetName(button, label);
            button.SetResourceReference(StyleProperty, "Switch");
            button.SetBinding(ToggleButton.IsCheckedProperty, new Binding(property) { Mode = BindingMode.OneWay });
            button.SetBinding(ButtonBase.CommandProperty, new Binding(nameof(PanelModel.Send)));
            place.Child = button;
        }

        private T Find<T>(string name) where T : class => Root.FindName(name) as T
            ?? throw new InvalidOperationException("패널에 " + name + " 요소가 없습니다.");

        private static ImageSource? AppIcon()
        {
            using (var stream = typeof(PanelWindow).Assembly.GetManifestResourceStream("icon.png"))
            {
                if (stream == null) return null;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }
    }
}
