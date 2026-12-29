using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LidAwake.Core;
using Forms = System.Windows.Forms;

namespace LidAwake.Ui
{
    /// <summary>작업 표시줄 하나. 화면마다 하나씩 있을 수 있다.</summary>
    internal sealed class Taskbar
    {
        private Taskbar(IntPtr handle, UiNative.Rect area, bool primary) { Handle = handle; Area = area; Primary = primary; Screen = Forms.Screen.FromHandle(handle).DeviceName; }

        public IntPtr Handle { get; }
        public UiNative.Rect Area { get; }
        public bool Primary { get; }
        /// <summary>"\\.\DISPLAY1" 같은 화면 이름</summary>
        public string Screen { get; }

        public static IReadOnlyList<Taskbar> All()
        {
            var found = new List<Taskbar>();
            foreach (var name in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
                for (var window = BarNative.FindWindowEx(IntPtr.Zero, IntPtr.Zero, name, null); window != IntPtr.Zero;
                     window = BarNative.FindWindowEx(IntPtr.Zero, window, name, null))
                    if (BarNative.GetWindowRect(window, out var area)) found.Add(new Taskbar(window, area, name == "Shell_TrayWnd"));
            return found;
        }
    }

    /// <summary>
    /// 작업 표시줄 안에 붙는 막대. Windows에는 앱이 막대를 넣는 정식 방법이 없어, 투명 창을 작업 표시줄의 자식 창으로 붙인다.
    /// 자식 창은 탐색기와 입력 처리를 함께 쓰므로, 앱이나 탐색기 한쪽이 느려져도 서로 멈추지 않게 전용 스레드에서 돌린다.
    /// 붙일 수 없으면(세로 작업 표시줄, 앱 아이콘이 가득 참) 조용히 숨는다. 알림 영역 아이콘은 그대로 남아 있다.
    /// </summary>
    internal sealed class TaskbarBar : IDisposable
    {
        /// <summary>시계만 있는 보조 화면의 작업 표시줄에서 오른쪽에 비워 두는 폭</summary>
        private const double ClockRoom = 100;
        private const double Margin = 8;
        private const int DragStart = 4;
        private static readonly TimeSpan TipDelay = TimeSpan.FromSeconds(0.5), TipStay = TimeSpan.FromSeconds(8);

        private readonly Dispatcher ui;
        private readonly Thread thread;
        private Dispatcher loop = null!;

        // 여기부터는 막대 스레드에서만 쓴다.
        private DispatcherTimer watch = null!, escape = null!, tipTimer = null!;
        private BarLook? look, drawn;
        private bool shown, hover, pressed, dragging, closed, reported;
        private string screen = "";
        private int? wanted;
        private Surface? bar, ghost, tip;
        private Spot? spot;
        private UiNative.Point grab, origin;
        private int pressedAt;
        private TaskbarItems? items;
        private IntPtr itemsOf;
        private bool reading;
        private int readAgain, sinceRead;
        private long openWindows;

        /// <summary>눌렀다 뗐다. 막대의 화면 자리(픽셀)와 누른 때(Environment.TickCount와 같은 시계)를 함께 보낸다.</summary>
        public event Action<UiNative.Rect, int>? Clicked;
        public event Action? MenuRequested;
        /// <summary>끌어 옮겼다. 화면 이름과 작업 표시줄 왼쪽 끝에서의 거리(100% 배율 기준)</summary>
        public event Action<string, int>? Moved;

        public TaskbarBar(Dispatcher ui)
        {
            this.ui = ui;
            using (var ready = new ManualResetEventSlim())
            {
                thread = new Thread(() =>
                {
                    loop = Dispatcher.CurrentDispatcher;
                    // 막대가 잘못돼도 앱은 계속 돌아야 한다. 덮개 설정을 되돌릴 책임이 앱에 있다.
                    loop.UnhandledException += (_, e) => { Report(e.Exception); e.Handled = true; };
                    // 탐색기가 다시 시작하거나 모니터를 빼면 작업 표시줄과 함께 막대도 사라진다. 주기적으로 확인해 다시 붙인다.
                    watch = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, __) => Watch(), loop);
                    escape = new DispatcherTimer(DispatcherPriority.Input, loop) { Interval = TimeSpan.FromMilliseconds(50) };
                    escape.Tick += (_, __) => { if ((BarNative.GetAsyncKeyState(0x1B) & 0x8001) != 0) StopDrag(); };
                    tipTimer = new DispatcherTimer(DispatcherPriority.Input, loop);
                    tipTimer.Tick += (_, __) => { if (tip == null) ShowTip(); else HideTip(); };
                    ready.Set();
                    Dispatcher.Run();
                }) { IsBackground = true, Name = "작업 표시줄 막대" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                ready.Wait();
            }
        }

        /// <param name="screen">놓을 화면. 빈 글이거나 지금 없는 화면이면 주 화면</param>
        /// <param name="x">작업 표시줄 왼쪽 끝에서의 거리(100% 배율 기준). null이면 처음 자리(시계 쪽, 없으면 왼쪽 끝)</param>
        public void Set(BarLook look, bool shown, string screen, int? x) => loop.BeginInvoke(new Action(() =>
        {
            if (closed || look.Equals(this.look) && shown == this.shown && screen == this.screen && x == wanted) return;
            this.look = look; this.shown = shown; this.screen = screen; wanted = x;
            Check();
        }));

        public void Dispose()
        {
            if (!thread.IsAlive) return;
            loop.BeginInvoke(new Action(() =>
            {
                closed = true;
                watch.Stop();
                StopDrag();
                Remove();
                loop.BeginInvokeShutdown(DispatcherPriority.Normal);
            }), DispatcherPriority.Send);
            // 탐색기가 멈춰 있으면 창을 지우는 일도 멈춘다. 그때는 기다리지 않고 끝낸다.
            thread.Join(1000);
        }

        // ---- 자리 ----

        private sealed class Spot
        {
            public IntPtr Taskbar;
            public int X, Y, Width, Height;
            public double Scale;
            public bool SameSize(Spot? other) => other != null && Width == other.Width && Height == other.Height && Scale == other.Scale;
        }

        /// <summary>창이 새로 열리거나 닫히면 앱 아이콘도 움직인다. 그때와 30초마다 아이콘 자리를 다시 읽는다.</summary>
        private void Watch()
        {
            if (closed || dragging || !shown) return;
            var now = BarNative.OpenWindows();
            // 아이콘이 미끄러지는 중에 읽을 수 있어 한 번 더 읽는다.
            if (now != openWindows) { openWindows = now; readAgain = 2; }
            if (itemsOf != IntPtr.Zero && (readAgain > 0 || ++sinceRead >= 10)) Read(itemsOf);
            Check();
        }

        private void Read(IntPtr window)
        {
            var on = reading ? null : Taskbar.All().FirstOrDefault(t => t.Handle == window);
            if (on == null) return;
            reading = true; sinceRead = 0;
            if (readAgain > 0) readAgain--;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var found = TaskbarItems.Read(on);
                loop.BeginInvoke(new Action(() =>
                {
                    reading = false;
                    if (itemsOf == window) items = found;
                    Check();
                }));
            });
        }

        private void Check()
        {
            if (closed || dragging) return;
            var waiting = false;
            var next = shown && look != null ? Find(out waiting) : null;
            if (next == null) { if (!waiting) Remove(); return; }

            var fresh = bar == null || bar.Handle == IntPtr.Zero || BarNative.GetParent(bar.Handle) != next.Taskbar;
            if (fresh)
            {
                Remove();
                bar = new Surface(this);
                if (!bar.Attach(next)) { Remove(); return; }
            }
            else if (spot == null || !spot.SameSize(next) || spot.X != next.X || spot.Y != next.Y) bar!.Place(next);
            var redraw = fresh || !next.SameSize(spot) || !look!.Equals(drawn);
            spot = next;
            if (redraw) { Draw(); if (tip != null) ShowTip(); }
            if (fresh) bar!.Show();
        }

        /// <param name="waiting">아이콘 자리를 아직 몰라 기다리는 중. 몇 분의 1초면 끝난다.</param>
        private Spot? Find(out bool waiting)
        {
            waiting = false;
            var all = Taskbar.All();
            var chosen = all.FirstOrDefault(t => t.Screen == screen);
            // 모니터를 빼 두었으면 주 화면에 두되 저장한 자리는 지우지 않는다. 다시 꽂으면 돌아간다.
            var asked = chosen != null || screen.Length == 0;
            chosen = chosen ?? all.FirstOrDefault(t => t.Primary);
            if (chosen == null || chosen.Area.Width <= chosen.Area.Height) return null;

            if (itemsOf != chosen.Handle) { itemsOf = chosen.Handle; items = null; }
            if (items == null) { waiting = true; Read(chosen.Handle); return null; }

            var scale = Math.Max(1, BarNative.GetDpiForWindow(chosen.Handle) / 96.0);
            int Pixels(double length) => (int)Math.Round(length * scale);
            var place = new Spot { Taskbar = chosen.Handle, Scale = scale, Width = BarArt.Width(look!, scale), Height = Math.Min(Pixels(BarArt.Height), chosen.Area.Height) };
            var tray = BarNative.FindWindowEx(chosen.Handle, IntPtr.Zero, "TrayNotifyWnd", null);
            var right = tray != IntPtr.Zero && BarNative.GetWindowRect(tray, out var trayArea) && trayArea.Width > 0
                ? trayArea.Left - chosen.Area.Left - Pixels(Margin) : chosen.Area.Width - Pixels(ClockRoom);
            if (items.Tray != null) right = Math.Min(right, items.Tray.Value - Pixels(Margin));
            var x = BarPlace.Find(asked && wanted != null ? Pixels(wanted.Value) : (int?)null, place.Width, Pixels(Margin / 2), right - place.Width,
                Others(chosen), items.Icons, Pixels(Margin / 2));
            if (x == null) return null;
            place.X = x.Value;
            place.Y = (chosen.Area.Height - place.Height) / 2;
            return place;
        }

        /// <summary>작업 표시줄에 붙은 다른 프로그램의 막대. 이름을 가리지 않고 탐색기 것이 아니면 모두 피한다.</summary>
        private IEnumerable<KeyValuePair<int, int>> Others(Taskbar on)
        {
            var spans = new List<KeyValuePair<int, int>>();
            var explorer = BarNative.ProcessOf(on.Handle);
            var own = BarNative.ProcessOf(IntPtr.Zero);
            // 훑는 중에 창 순서가 바뀌면 끝없이 돌 수 있어 횟수를 막아 둔다.
            var left = 200;
            for (var window = BarNative.GetWindow(on.Handle, BarNative.FirstChild); window != IntPtr.Zero && left-- > 0; window = BarNative.GetWindow(window, BarNative.Next))
            {
                var process = BarNative.ProcessOf(window);
                if (process == explorer || process == own || !BarNative.IsWindowVisible(window) || !BarNative.GetWindowRect(window, out var area)) continue;
                spans.Add(new KeyValuePair<int, int>(area.Left - on.Area.Left, area.Right - on.Area.Left));
            }
            return spans;
        }

        private void Remove()
        {
            hover = pressed = false;
            HideTip();
            bar?.Destroy();
            bar = null; spot = null; drawn = null;
        }

        private void Draw(byte alpha = 255)
        {
            if (bar == null || bar.Handle == IntPtr.Zero || spot == null || look == null) return;
            bar.Paint(BarArt.Draw(look, spot.Width, spot.Height, spot.Scale, hover && !dragging ? BarMode.Hover : BarMode.Rest), alpha);
            bar.Name("깨어있기: " + look.Tip);
            drawn = look;
        }

        /// <summary>그림만으로는 알기 어려운 상태를 막대 위에 글로 보인다. 화면 밖으로 나가지 않게 한다.</summary>
        private void ShowTip()
        {
            HideTip();
            if (!hover || pressed || bar == null || spot == null || look == null || !BarNative.GetWindowRect(bar.Handle, out var area)) return;
            var image = BarArt.DrawTip(look, spot.Scale);
            var screen = Forms.Screen.FromHandle(bar.Handle).Bounds;
            var gap = (int)Math.Round(Margin * spot.Scale);
            var x = Math.Max(screen.Left + gap, Math.Min(screen.Right - gap - image.PixelWidth, (area.Left + area.Right - image.PixelWidth) / 2));
            var above = area.Top - gap - image.PixelHeight;
            tip = new Surface(null);
            tip.Name(look.Tip);
            tip.Paint(image, 255);
            tip.Follow(x, above >= screen.Top ? above : area.Bottom + gap);
            tipTimer.Interval = TipStay;
            tipTimer.Start();
        }

        private void HideTip()
        {
            tipTimer.Stop();
            tip?.Destroy();
            tip = null;
        }

        // ---- 마우스 ----

        private void Press()
        {
            if (bar == null || !BarNative.GetCursorPos(out origin) || !BarNative.GetWindowRect(bar.Handle, out var area)) return;
            grab = new UiNative.Point { X = origin.X - area.Left, Y = origin.Y - area.Top };
            HideTip();      // 누른 뒤에는 마우스가 나갔다 와야 다시 보인다
            pressed = true; dragging = false;
            pressedAt = BarNative.GetMessageTime();
            BarNative.SetCapture(bar.Handle);
        }

        private void Move()
        {
            if (bar == null) return;
            if (!hover)
            {
                hover = true;
                BarNative.WatchLeave(bar.Handle);
                if (!dragging) Draw();
                if (!pressed) { tipTimer.Interval = TipDelay; tipTimer.Start(); }
            }
            if (!pressed || !BarNative.GetCursorPos(out var at)) return;
            if (!dragging && Math.Max(Math.Abs(at.X - origin.X), Math.Abs(at.Y - origin.Y)) >= DragStart) StartDrag();
            if (dragging) ghost?.Follow(at.X - grab.X, at.Y - grab.Y);
        }

        private void Release()
        {
            if (!pressed) return;
            var moved = dragging;
            var known = BarNative.GetCursorPos(out var at);
            if (moved && known) Drop(at);
            StopDrag();
            var when = pressedAt;
            if (!moved && bar != null && BarNative.GetWindowRect(bar.Handle, out var area)) ui.BeginInvoke(new Action(() => Clicked?.Invoke(area, when)));
        }

        private void StartDrag()
        {
            if (spot == null || look == null) return;
            dragging = true;
            BarNative.GetAsyncKeyState(0x1B);   // 전에 누른 Esc의 흔적을 지운다.
            ghost = new Surface(null);
            ghost.Paint(BarArt.Draw(look, spot.Width, spot.Height, spot.Scale, BarMode.Dragged), 0xB4);
            Draw(0x5A);     // 원래 자리는 흐리게 남겨 어디서 왔는지 보이게 한다.
            escape.Start();
        }

        private void StopDrag()
        {
            escape.Stop();
            var moved = dragging;
            pressed = dragging = false;
            ghost?.Destroy();
            ghost = null;
            if (bar != null && bar.Handle != IntPtr.Zero && BarNative.GetCapture() == bar.Handle) BarNative.ReleaseCapture();
            // 창의 메시지를 처리하는 중에 그 창을 지울 수 있으므로 자리 맞추기는 뒤로 미룬다.
            if (moved && !closed) { hover = false; Draw(); loop.BeginInvoke(new Action(Check)); }
        }

        /// <summary>놓은 화면의 작업 표시줄로 옮긴다. 작업 표시줄 위가 아니어도 그 화면이면 된다.</summary>
        private void Drop(UiNative.Point at)
        {
            var name = Forms.Screen.FromPoint(new System.Drawing.Point(at.X, at.Y)).DeviceName;
            var target = Taskbar.All().FirstOrDefault(t => t.Screen == name);
            if (target == null || spot == null) return;
            var scale = Math.Max(1, BarNative.GetDpiForWindow(target.Handle) / 96.0);
            var x = (int)Math.Round((at.X - target.Area.Left) / scale - grab.X / spot.Scale);
            screen = name; wanted = x;
            ui.BeginInvoke(new Action(() => Moved?.Invoke(name, x)));
        }

        private void Report(Exception error)
        {
            if (reported) return;   // 3초마다 같은 오류가 쌓이지 않게 한 번만 남긴다.
            reported = true;
            Log.Write("작업 표시줄 막대 오류", error);
        }

        // ---- 창 ----

        /// <summary>
        /// 점마다 투명도를 갖는 창. owner가 있으면 막대, 없으면 끄는 동안 커서를 따라다니는 그림자 막대나 말풍선이다.
        /// 순서가 중요하다: 숨긴 투명 창을 만들고 → 자식으로 붙이고 → 그리고 → 보인다. 먼저 보인 창을 붙이면 화면에 나타나지 않는다.
        /// </summary>
        private sealed class Surface : Forms.NativeWindow
        {
            private const int Popup = unchecked((int)0x80000000), Child = 0x40000000, ClipSiblings = 0x04000000, Style = -16;
            private const int Layered = 0x00080000, NoActivate = 0x08000000, ToolWindow = 0x80, Topmost = 0x8, ClickThrough = 0x20;
            private const uint KeepSize = 0x0001, Quiet = 0x0010, FrameChanged = 0x0020;
            private readonly TaskbarBar? owner;
            private string name = "";
            private bool visible;

            public Surface(TaskbarBar? owner)
            {
                this.owner = owner;
                CreateHandle(new Forms.CreateParams { Caption = "깨어있기", Style = Popup, Width = 1, Height = 1,
                    ExStyle = Layered | NoActivate | ToolWindow | (owner == null ? Topmost | ClickThrough : 0) });
            }

            public bool Attach(Spot at)
            {
                BarNative.SetWindowLong(Handle, Style, BarNative.GetWindowLong(Handle, Style) & ~Popup | Child | ClipSiblings);
                if (BarNative.SetParent(Handle, at.Taskbar) == IntPtr.Zero && BarNative.GetParent(Handle) != at.Taskbar) return false;
                return BarNative.SetWindowPos(Handle, IntPtr.Zero, at.X, at.Y, at.Width, at.Height, Quiet | FrameChanged);
            }

            public void Place(Spot at) => BarNative.SetWindowPos(Handle, IntPtr.Zero, at.X, at.Y, at.Width, at.Height, Quiet);

            public void Show() => BarNative.ShowWindow(Handle, 4);

            public void Follow(int x, int y)
            {
                BarNative.SetWindowPos(Handle, new IntPtr(-1), x, y, 0, 0, KeepSize | Quiet);
                if (visible) return;
                visible = true;
                Show();
            }

            public void Destroy() { if (Handle != IntPtr.Zero) DestroyHandle(); }

            /// <summary>화면 읽기 프로그램이 읽을 이름</summary>
            public void Name(string text) { if (text != name) { name = text; BarNative.SetWindowText(Handle, text); } }

            public void Paint(BitmapSource image, byte alpha) => BarNative.Paint(Handle, image, alpha);

            protected override void OnThreadException(Exception e) => owner?.Report(e);

            protected override void WndProc(ref Forms.Message m)
            {
                if (owner == null) { base.WndProc(ref m); return; }
                switch (m.Msg)
                {
                    case 0x21: m.Result = new IntPtr(3); return;            // WM_MOUSEACTIVATE: 누르고 있던 창의 초점을 빼앗지 않는다
                    case 0x20: BarNative.Arrow(); m.Result = new IntPtr(1); return;     // WM_SETCURSOR
                    case 0x201: case 0x203: owner.Press(); return;          // WM_LBUTTONDOWN, WM_LBUTTONDBLCLK
                    case 0x200: owner.Move(); return;                       // WM_MOUSEMOVE
                    case 0x202: owner.Release(); return;                    // WM_LBUTTONUP
                    case 0x215: if (owner.pressed && m.LParam != Handle) owner.StopDrag(); return;      // WM_CAPTURECHANGED
                    case 0x2A3: owner.hover = false; owner.HideTip(); if (!owner.dragging) owner.Draw(); return;      // WM_MOUSELEAVE
                    case 0x205: owner.ui.BeginInvoke(new Action(() => owner.MenuRequested?.Invoke())); return;      // WM_RBUTTONUP: 넘기면 작업 표시줄의 메뉴도 뜬다
                }
                base.WndProc(ref m);
            }
        }
    }

    /// <summary>막대에 쓰는 Windows 호출</summary>
    internal static class BarNative
    {
        public const uint FirstChild = 5, Next = 2;

#pragma warning disable 0649, 0169 // 0으로 두는 값
        [StructLayout(LayoutKind.Sequential)] private struct Size { public int Width, Height; }
        [StructLayout(LayoutKind.Sequential)] private struct Blend { public byte Operation, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapHeader
        {
            public int Size, Width, Height; public short Planes, Bits;
            public int Compression, ImageSize, XPerMeter, YPerMeter, Used, Important;
        }
        [StructLayout(LayoutKind.Sequential)] private struct TrackMouse { public int Size, Flags; public IntPtr Window; public int HoverTime; }
#pragma warning restore 0649, 0169

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowExW")]
        public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string? title);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetWindowRect(IntPtr window, out UiNative.Rect area);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr window, uint which);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr window);
        [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] public static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] public static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool ShowWindow(IntPtr window, int how);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SetWindowTextW")] [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowText(IntPtr window, string text);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool GetCursorPos(out UiNative.Point point);
        [DllImport("user32.dll")] public static extern IntPtr SetCapture(IntPtr window);
        [DllImport("user32.dll")] public static extern IntPtr GetCapture();
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
        /// <summary>처리 중인 메시지가 생긴 때. 막대 스레드가 늦게 받아도 실제로 누른 때를 알려 준다.</summary>
        [DllImport("user32.dll")] public static extern int GetMessageTime();
        private delegate bool EachWindow(IntPtr window, IntPtr data);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EachWindow each, IntPtr data);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        [DllImport("user32.dll", EntryPoint = "LoadCursorW")] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
        [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr cursor);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TrackMouseEvent(ref TrackMouse track);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, IntPtr at, ref Size size, IntPtr source, ref UiNative.Point from, uint key, ref Blend blend, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr device);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr device);
        [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr device);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr device, IntPtr item);
        [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr item);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr device, ref BitmapHeader header, uint usage, out IntPtr bits, IntPtr section, uint offset);

        /// <summary>보이는 창이 달라졌는지 알아보는 값. 창의 이름이나 내용은 읽지 않는다.</summary>
        public static long OpenWindows()
        {
            long sum = 0;
            EnumWindows((window, _) => { if (IsWindowVisible(window)) sum += window.ToInt64() * 31 + 1; return true; }, IntPtr.Zero);
            return sum;
        }

        /// <summary>창을 만든 프로그램의 번호. 창을 주지 않으면 이 앱</summary>
        public static uint ProcessOf(IntPtr window)
        {
            if (window == IntPtr.Zero) return GetCurrentProcessId();
            GetWindowThreadProcessId(window, out var process);
            return process;
        }

        public static void Arrow() => SetCursor(LoadCursor(IntPtr.Zero, new IntPtr(32512)));

        /// <summary>마우스가 창을 벗어나면 WM_MOUSELEAVE를 한 번 보내 달라고 한다.</summary>
        public static void WatchLeave(IntPtr window)
        {
            var track = new TrackMouse { Size = Marshal.SizeOf(typeof(TrackMouse)), Flags = 2, Window = window };
            TrackMouseEvent(ref track);
        }

        /// <summary>투명도를 곱해 둔 그림을 창에 그대로 올린다. 창 크기도 그림에 맞춰진다.</summary>
        public static void Paint(IntPtr window, BitmapSource image, byte alpha)
        {
            int width = image.PixelWidth, height = image.PixelHeight;
            var screen = GetDC(IntPtr.Zero);
            var memory = CreateCompatibleDC(screen);
            var header = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
            var bitmap = CreateDIBSection(memory, ref header, 0, out var bits, IntPtr.Zero, 0);
            try
            {
                if (bitmap == IntPtr.Zero) return;
                image.CopyPixels(System.Windows.Int32Rect.Empty, bits, width * height * 4, width * 4);
                var old = SelectObject(memory, bitmap);
                var size = new Size { Width = width, Height = height };
                var from = new UiNative.Point();
                var blend = new Blend { Alpha = alpha, Format = 1 };
                UpdateLayeredWindow(window, screen, IntPtr.Zero, ref size, memory, ref from, 0, ref blend, 2);
                SelectObject(memory, old);
            }
            finally
            {
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                DeleteDC(memory);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }
    }
}
