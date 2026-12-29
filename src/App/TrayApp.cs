using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using LidAwake.Core;
using LidAwake.Native;
using LidAwake.Ui;
using Forms = System.Windows.Forms;
using Trigger = LidAwake.Core.Trigger;

namespace LidAwake
{
    /// <summary>작업 표시줄 막대·알림 영역 아이콘·화면·Windows 알림을 엔진에 잇는다. 켜고 끄는 판단은 엔진에만 둔다.</summary>
    internal sealed class TrayApp : IDisposable
    {
        private readonly FileStore store = new FileStore(AppFolder.Path);
        private readonly Settings settings;
        private readonly MessageWindow messages;
        private readonly PowerHost power;
        private readonly Engine engine;
        private readonly Detector detector;
        private readonly PanelWindow panel;
        private readonly TaskbarBar bar;
        private readonly Forms.NotifyIcon tray;
        private readonly DispatcherTimer timer;
        private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        private string shownIcon = "";
        private bool ended;

        /// <summary>처음 실행 안내에 답하기 전에는 켜거나 덮개 설정을 바꾸지 않는다.</summary>
        private bool Ready => settings.Introduced && !ended;

        public TrayApp()
        {
            var text = store.Read(Settings.FileName);
            var saved = Json.Read<Settings>(text);
            if (saved == null && !string.IsNullOrWhiteSpace(text)) { store.Write(Settings.FileName + ".bad", text!); Log.Write("설정 파일을 읽을 수 없어 기본값으로 시작"); }
            settings = saved ?? new Settings();

            messages = new MessageWindow();
            power = new PowerHost(() => messages.Handle);
            engine = new Engine(settings, Save, power, LeaseFile.Open(store), new UsageLog(store, DateTime.UtcNow),
                ProcessMonitor.IsRunning, () => DateTime.UtcNow, After);
            detector = new Detector(ui, settings, hits => { if (Ready) engine.ApplyAuto(hits); }, value => { if (Ready) engine.FeedHeat(value); });
            panel = new PanelWindow(Handle);
            bar = new TaskbarBar(ui);
            bar.Clicked += (from, pressedAt) => { if (Ready) { engine.Refresh(); panel.Toggle(pressedAt, from); } };
            bar.MenuRequested += () => { if (Ready) Menus.Show(BuildMenu(), Handle, null); };
            bar.Moved += (screen, x) => { settings.BarScreen = screen; settings.BarX = x; Save(); Show(); };
            tray = new Forms.NotifyIcon();
            var trayPressedAt = 0;
            tray.MouseDown += (_, __) => trayPressedAt = Environment.TickCount;
            tray.MouseUp += (_, e) =>
            {
                if (!Ready) return;
                if (e.Button == Forms.MouseButtons.Left) { engine.Refresh(); panel.Toggle(trayPressedAt); }
                else if (e.Button == Forms.MouseButtons.Right) Menus.Show(BuildMenu(), Handle, null);
            };

            engine.Changed += Show;
            engine.DetectRequested += detector.Request;
            engine.Notified += Deliver;
            messages.Lid += closed => { power.LidState = closed ? LidPosition.Closed : LidPosition.Open; engine.LidChanged(); };
            messages.Power += () => { if (Ready) engine.Tick(); };
            messages.Resumed += () => { power.Invalidate(); if (Ready) engine.Woke(); };
            messages.SessionEnding += Quit;
            messages.CloseRequested += Quit;
            messages.HotKey += action => { if (Ready) Handle(action); };
            messages.LookChanged += () => { Theme.Refresh(); shownIcon = ""; Show(); };
            timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(15) };
            timer.Tick += (_, __) => { detector.ReadHeat(); engine.Tick(); };
        }

        public void Start()
        {
            // 지난 실행이 남긴 덮개 설정을 되돌리는 일이 가장 먼저다.
            engine.Start();
            Show();
            tray.Visible = true;
            LoginItem.Refresh();
            if (settings.Hotkeys && !messages.RegisterKeys()) { settings.Hotkeys = false; Save(); }
            ui.BeginInvoke(new Action(() =>
            {
                Introduce();
                if (!Ready) return;
                detector.ReadHeat();
                timer.Start();
                engine.Tick();
            }), DispatcherPriority.ApplicationIdle);
        }

        /// <summary>이미 실행 중인데 다시 열었을 때 화면을 보여 준다.</summary>
        public void Reveal() => ui.BeginInvoke(new Action(() => { if (Ready) { engine.Refresh(); panel.Open(); } }));

        private void Introduce()
        {
            if (settings.Introduced) return;
            var keep = Dialogs.Confirm("덮개를 닫아도 계속 실행할까요?",
                "켜져 있는 동안 Windows 전원 설정의 '덮개를 닫을 때' 동작을 '아무 것도 안 함'으로 바꾸고, 끄면 원래 값으로 되돌립니다. 관리자 권한은 필요 없습니다.\n\n" +
                "Claude·Codex·Gemini 앱이나 다운로드가 실행 중이면 자동으로 켜집니다. 배터리가 20% 아래로 내려가면 깨어있기가 스스로 꺼집니다. 설정에서 언제든 바꿀 수 있습니다.\n\n" +
                "지금 상태는 작업 표시줄의 아이콘에 항상 보입니다. 누르면 화면이 열리고, 끌면 자리를 옮길 수 있습니다.",
                "계속 실행", "원래 설정대로");
            // 답하기 전에 로그아웃하거나 앱이 닫히면 대답으로 치지 않고 다음에 다시 묻는다.
            if (ended || ui.HasShutdownStarted) return;
            settings.LidMode = keep;
            settings.Introduced = true;
            Save();
            engine.Refresh();
            panel.Open();
        }

        private void Save() => store.Write(Settings.FileName, Json.Write(settings));

        private IDisposable After(TimeSpan delay, Action action)
        {
            var once = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = delay };
            once.Tick += (_, __) => { once.Stop(); if (!ended) action(); };
            once.Start();
            return new Stopper(once);
        }

        private sealed class Stopper : IDisposable
        {
            private readonly DispatcherTimer timer;
            public Stopper(DispatcherTimer timer) { this.timer = timer; }
            public void Dispose() => timer.Stop();
        }

        // ---- 표시와 알림 ----

        private void Show()
        {
            if (ended) return;
            var data = engine.Snapshot();
            panel.Update(data);
            bar.Set(BarLook.Now(data), settings.ShowBar, settings.BarScreen, settings.BarX);
            var size = Forms.SystemInformation.SmallIconSize.Width;
            var text = data.Warning && data.Icon == AwakeIcon.Warning ? "" : data.TrayTime;
            var key = $"{data.Icon}|{text}|{size}|{Theme.TaskbarLight}";
            if (key != shownIcon)
            {
                shownIcon = key;
                var old = tray.Icon;
                tray.Icon = TrayArt.Render(data.Icon, text, size, Theme.TaskbarLight);
                old?.Dispose();
            }
            // 트레이 도움말은 63자까지만 들어간다.
            var tip = data.Title + (data.TimeLeft == "" ? "" : " · " + data.TimeLeft + " 남음") + " · " + data.Detail;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 62) + "…" : tip;
        }

        private void Deliver(NoticeMessage notice)
        {
            if (notice.Delivery.Sound) Alerts.Speak(notice.Speech);
            if (NtfyTopic.Valid(settings.NtfyTopic)) _ = Alerts.PushAsync(settings.NtfyTopic, notice.Title, notice.Message, notice.Delivery.Priority);
        }

        private async void TestAlert()
        {
            var topic = settings.NtfyTopic;
            if (settings.SoundEnabled) Alerts.Speak("깨어있기 시험 알림입니다");
            if (!NtfyTopic.Valid(topic))
            {
                if (!settings.SoundEnabled) Dialogs.Alert("알림 방법이 꺼져 있습니다", "경고음을 켜거나 휴대폰 알림(ntfy)을 설정해 주세요.");
                return;
            }
            if (!await Alerts.PushAsync(topic, "깨어있기 시험 알림", "이 알림이 보이면 휴대폰 알림이 잘 설정된 것입니다.", 3))
                Dialogs.Alert("휴대폰 알림을 보내지 못했습니다", "인터넷 연결과 주제 이름을 확인해 주세요.");
        }

        // ---- 동작 ----

        private bool AllowChange() => engine.Jobs.Count == 0 || Dialogs.Confirm("연결한 작업이 남아 있습니다",
            "작업 연결을 해제하면 실행 중에 노트북이 잠들 수 있습니다. 작업 자체는 종료하지 않습니다.", "연결 해제 후 변경");

        private void Begin(int? minutes = null, IReadOnlyList<JobIdentity>? jobs = null)
        {
            switch (engine.Activate(minutes, false, jobs))
            {
                case StartResult.Protected:
                    Dialogs.Alert("보호 기능 작동 중", $"{engine.Cutoff ?? "보호"} 상태가 해제된 후 다시 켜세요."); break;
                case StartResult.Failed:
                    Dialogs.Alert("잠자기 방지를 켜지 못했습니다", "Windows가 요청을 받지 않았습니다. 잠시 뒤 다시 시도하세요."); break;
            }
        }

        private void Handle(string action)
        {
            try { Run(action); }
            finally { if (!ended) Show(); }
        }

        private void Run(string action)
        {
            var split = action.IndexOf(':');
            var name = split < 0 ? action : action.Substring(0, split);
            var value = split < 0 ? "" : action.Substring(split + 1);
            switch (name)
            {
                case "settings": Menus.Show(BuildMenu(), Handle, panel.SettingsAnchor); return;
                case "recover": engine.Recover(); return;
                case "travel": SwitchTravel(); return;
                case "quit": if (AllowChange()) Leave(); return;
                case "toggle": Toggle(value); return;
                case "notice": ChangeNotice(value); return;
                case "ntfy": SetupNtfy(); return;
                case "test": TestAlert(); return;
                case "bar": MoveBar(value); return;
                case "trigger": ChangeTrigger(value); return;
                case "addfile": AddTriggerFile(); return;
                case "addapp": AddTrigger(value); return;
                case "saveprofile": SaveProfile(value); return;
                case "smart": ToggleSmart(); return;
                case "hotkeys": ToggleKeys(); return;
                case "clear":
                    if (Dialogs.Confirm("최근 기록과 오늘의 집계 지우기", "이 노트북에 저장한 깨어있기 사용 기록과 오늘의 합계가 지워집니다.", "지우기")) engine.ClearHistory();
                    return;
                case "power" when engine.Active: if (AllowChange()) engine.Deactivate(); return;
            }
            // 이동 모드이거나 복구를 확인하지 못한 동안에는 새로 켜지 않고 상태를 보여 준다.
            if (engine.Travel || engine.NeedsRecovery) { panel.Open(); return; }
            switch (name)
            {
                case "power": Begin(); return;
                case "jobs": ChooseJobs(); return;
                case "display": if (!engine.SetDisplay(!settings.KeepDisplay)) Dialogs.Alert("화면 설정 변경 실패", "기존 잠자기 방지는 그대로 유지합니다."); return;
                case "more":
                    Menus.Show(SessionPolicy.Durations.Select(m => MenuEntry.Item(m < 60 ? $"{m}분" : $"{m / 60}시간", $"time:{m}")), Handle, panel.MoreAnchor);
                    return;
                case "time":
                    if (int.TryParse(value, out var minutes) && (minutes == 0 || SessionPolicy.Durations.Contains(minutes)) && AllowChange()) Begin(minutes == 0 ? (int?)null : minutes);
                    return;
                case "extend":
                    if (!int.TryParse(value, out var more) || !engine.Extend(more)) panel.Open();
                    return;
                case "profile": SelectProfile(value); return;
                case "toauto":
                    if (Dialogs.Confirm("자동 감지에 맡길까요?", "타이머나 작업 연결을 해제합니다. 감지 대상이 없으면 잠자기 방지가 바로 꺼질 수 있습니다.", "자동으로 전환")) engine.ReturnToAuto();
                    return;
            }
        }

        private void SwitchTravel()
        {
            if (engine.Travel) { engine.SetTravel(false); return; }
            if (!Dialogs.Confirm("이동 모드를 시작할까요?",
                "이 앱의 잠자기 방지를 해제하고 자동 켜기를 멈춥니다. 노트북이 잠들면 실행 중인 작업이 일시 중지될 수 있습니다. 다른 앱의 요청은 그대로 둡니다.", "이동 모드 시작")) return;
            engine.SetTravel(true);
            panel.Open();
        }

        private void ChooseJobs()
        {
            var current = engine.Jobs.ToList();
            var choices = current.Concat(ProcessMonitor.Candidates().Where(j => !current.Contains(j))).ToList();
            if (choices.Count == 0) { Dialogs.Alert("연결 가능한 작업 없음", "작업을 시작한 뒤 다시 시도하세요."); return; }
            var picked = Dialogs.PickJobs(choices, current);
            if (picked == null) return;
            // 고르는 동안 끝났거나 이동 모드로 바뀌었을 수 있다.
            var running = picked.Where(ProcessMonitor.IsRunning).ToList();
            if (running.Count == 0) { Dialogs.Alert("실행 중인 작업을 선택하세요", "이전에 선택한 유지 방식은 그대로 둡니다."); return; }
            Begin(null, running);
            if (engine.Active) panel.Open();
        }

        private void SelectProfile(string name)
        {
            var profile = settings.Profile(name);
            if (profile == null) return;
            var text = profile.Summary + "\n배터리와 발열 보호 설정은 그대로 둡니다. 기존 타이머와 연결한 작업은 유지합니다.";
            if (engine.AutoStarted && (!profile.Auto || profile.Smart != settings.Smart)) text += "\n진행 중인 자동 세션은 직접 끌 때까지 유지합니다. 새 감지 방식은 다음 세션부터 적용합니다.";
            if (name == "외출") text += "\n이동 전에는 별도로 이동 모드를 켜세요.";
            if (Dialogs.Confirm($"{name} 프로필 적용", text, "적용") && !engine.ApplyProfile(name))
                Dialogs.Alert("프로필 변경 실패", "기존 잠자기 방지를 유지합니다.");
        }

        private void SaveProfile(string name)
        {
            if (Dialogs.Confirm($"{name} 프로필에 저장", settings.CurrentProfile().Summary + "\n이 프로필의 이전 설정을 바꿉니다.", "저장")) engine.SaveProfile(name);
        }

        private void ToggleSmart()
        {
            if (!settings.Smart && !Dialogs.Confirm("스마트 자동 감지 켜기",
                "Claude·Codex·Gemini의 CPU 활동으로 작업 여부를 추정합니다. 원격 응답을 기다릴 때는 놓칠 수 있으므로 중요한 작업은 직접 연결하세요. 현재 자동 세션은 끌 때까지 유지합니다.", "켜기")) return;
            engine.SetSmart(!settings.Smart);
        }

        private void ToggleKeys()
        {
            if (settings.Hotkeys) { messages.UnregisterKeys(); settings.Hotkeys = false; }
            else if (messages.RegisterKeys()) settings.Hotkeys = true;
            else Dialogs.Alert("단축키 등록 실패", "다른 앱과 충돌하는 단축키가 있어 두 단축키 모두 등록하지 않았습니다.");
            Save();
        }

        private void Toggle(string key)
        {
            switch (key)
            {
                case "lid": engine.SetLidMode(!settings.LidMode); return;
                case "onlyac": engine.SetOnlyOnAC(!settings.OnlyOnAC); return;
                case "battery": engine.SetBatteryGuard(!settings.BatteryGuard); return;
                case "heat": engine.SetHeatGuard(!settings.HeatGuard); return;
                case "auto": engine.SetAutoMode(!settings.AutoMode); return;
                case "time": settings.ShowTime = !settings.ShowTime; break;
                case "warn": settings.WarnEnabled = !settings.WarnEnabled; break;
                case "sound": settings.SoundEnabled = !settings.SoundEnabled; break;
                case "dedupe": settings.Deduplicate = !settings.Deduplicate; break;
                case "quiet": settings.Quiet = !settings.Quiet; break;
                case "login":
                    if (!LoginItem.Set(!LoginItem.Enabled)) Dialogs.Alert("시작 프로그램을 바꾸지 못했습니다", "Windows 설정 → 앱 → 시작 프로그램에서 직접 바꿔 주세요.");
                    return;
            }
            Save();
        }

        /// <param name="value">"show"는 보이기·숨기기, "reset"은 처음 자리, 나머지는 옮길 화면 이름</param>
        private void MoveBar(string value)
        {
            if (value == "show") settings.ShowBar = !settings.ShowBar;
            else { settings.BarScreen = value == "reset" ? "" : value; settings.BarX = null; }
            Save();
        }

        /// <param name="value">"Battery.enabled", "Battery.sound", "Battery.5"</param>
        private void ChangeNotice(string value)
        {
            var parts = value.Split('.');
            if (parts.Length != 2 || !Enum.TryParse(parts[0], out NoticeKind kind)) return;
            var option = settings.Notice(kind);
            if (parts[1] == "enabled") option.Enabled = !option.Enabled;
            else if (parts[1] == "sound") option.Sound = !option.Sound;
            else if (int.TryParse(parts[1], out var level) && level >= 1 && level <= 5) option.Priority = level;
            Save();
        }

        private void SetupNtfy()
        {
            var topic = Dialogs.AskNtfyTopic(settings.NtfyTopic, Alerts.RandomTopic);
            if (topic == null) return;
            settings.NtfyTopic = topic;
            Save();
        }

        /// <param name="value">"on.claude"은 켜고 끄기, "drop.app:이름"은 목록에서 빼기</param>
        private void ChangeTrigger(string value)
        {
            var dot = value.IndexOf('.');
            var trigger = settings.Triggers.FirstOrDefault(t => t.Id == value.Substring(dot + 1));
            if (dot < 0 || trigger == null) return;
            if (value.StartsWith("drop.", StringComparison.Ordinal)) { if (!trigger.BuiltIn) settings.Triggers.Remove(trigger); }
            else trigger.Enabled = !trigger.Enabled;
            Save();
            engine.RequestDetection();
        }

        private void AddTriggerFile()
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Title = "자동 켜기에 넣을 프로그램 선택", Filter = "프로그램 (*.exe)|*.exe", CheckFileExists = true,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) };
            if (picker.ShowDialog() != true) return;
            string? title = null;
            try { title = System.Diagnostics.FileVersionInfo.GetVersionInfo(picker.FileName).FileDescription; }
            catch (System.IO.IOException) { }
            AddTrigger(picker.FileName, title);
        }

        private void AddTrigger(string executable, string? title = null)
        {
            var added = Trigger.ForApp(executable, title);
            if (settings.Triggers.Any(t => t.ProcessNames.Contains(added.ProcessNames[0], StringComparer.OrdinalIgnoreCase)))
            {
                Dialogs.Alert("이미 목록에 있습니다", "같은 프로그램을 이미 감지하고 있습니다.");
                return;
            }
            settings.Triggers.Add(added);
            Save();
            engine.RequestDetection();
        }

        // ---- 메뉴 ----

        private IEnumerable<MenuEntry> BuildMenu()
        {
            engine.Refresh();
            var data = engine.Snapshot();
            var menu = new List<MenuEntry> { MenuEntry.Note(data.Title + " · " + data.Detail) };
            if (engine.Active && !engine.AutoStarted && settings.AutoMode && !engine.Travel) menu.Add(MenuEntry.Item("지금부터 자동 감지에 맡기기…", "toauto"));
            menu.Add(MenuEntry.Sub("현재 설정을 프로필에 저장", AwakeProfile.Names.Select(n => MenuEntry.Item(n + "…", "saveprofile:" + n))));
            menu.Add(MenuEntry.Item("스마트 자동 감지", "smart", settings.Smart));
            menu.Add(MenuEntry.Item("전역 단축키", "hotkeys", settings.Hotkeys));
            menu.Add(MenuEntry.Note("Ctrl+Alt+Shift+K 켜기·끄기 / Ctrl+Alt+Shift+E 30분 연장"));
            menu.Add(MenuEntry.Separator());
            menu.Add(MenuEntry.Item("덮개 닫아도 계속 실행", "toggle:lid", settings.LidMode));
            menu.Add(MenuEntry.Item("충전기 연결 중에만 (분리 시 덮개 유지 해제)", "toggle:onlyac", settings.OnlyOnAC, settings.LidMode, 1));
            menu.Add(MenuEntry.Item("화면도 켜 두기", "display", settings.KeepDisplay));
            menu.Add(MenuEntry.Item($"배터리 {SessionPolicy.BatteryLimit}% 미만이면 자동으로 끄기", "toggle:battery", settings.BatteryGuard));
            menu.Add(engine.Heat == HeatLevel.Unsupported ? MenuEntry.Note("발열 자동 끄기는 이 노트북에서 쓸 수 없음")
                : MenuEntry.Item("열 때문에 느려지면 자동으로 끄기", "toggle:heat", settings.HeatGuard));
            menu.Add(MenuEntry.Item("작업 표시줄에 남은 시간 표시", "toggle:time", settings.ShowTime));
            menu.Add(MenuEntry.Sub("작업 표시줄 아이콘", BarMenu()));
            menu.Add(MenuEntry.Sub("알림", AlertMenu()));
            menu.Add(MenuEntry.Separator());
            menu.Add(MenuEntry.Sub("자동 켜기", AutoMenu()));
            menu.Add(MenuEntry.Item("최근 기록과 오늘의 집계 지우기…", "clear"));
            menu.Add(MenuEntry.Item("로그인 시 자동 실행", "toggle:login", LoginItem.Enabled));
            menu.Add(MenuEntry.Separator());
            menu.Add(MenuEntry.Item("깨어있기 종료", "quit"));
            return menu;
        }

        private IEnumerable<MenuEntry> BarMenu()
        {
            yield return MenuEntry.Item("작업 표시줄에 아이콘 표시", "bar:show", settings.ShowBar);
            yield return MenuEntry.Separator();
            var screens = Taskbar.All();
            if (screens.Count > 1)
                foreach (var screen in screens)
                    yield return MenuEntry.Item((screen.Primary ? "주 화면" : "보조 화면") + $" ({screen.Screen.Replace(@"\\.\", "")})", "bar:" + screen.Screen,
                        settings.BarScreen == screen.Screen || settings.BarScreen == "" && screen.Primary, settings.ShowBar);
            yield return MenuEntry.Item("처음 자리로", "bar:reset", false, settings.ShowBar);
            yield return MenuEntry.Note("아이콘을 끌어도 옮길 수 있습니다");
        }

        private IEnumerable<MenuEntry> AlertMenu()
        {
            yield return MenuEntry.Item("전체 알림", "toggle:warn", settings.WarnEnabled);
            yield return MenuEntry.Item("노트북에서 경고음·음성", "toggle:sound", settings.SoundEnabled);
            yield return MenuEntry.Separator();
            yield return MenuEntry.Item(NtfyTopic.Valid(settings.NtfyTopic) ? "휴대폰 알림(ntfy): 설정됨, 바꾸기…" : "휴대폰 알림(ntfy) 설정…", "ntfy");
            yield return MenuEntry.Item("시험 알림 보내기", "test");
            yield return MenuEntry.Separator();
            foreach (var kind in NoticeInfo.All)
            {
                var option = settings.Notice(kind);
                var level = option.Priority == 0 ? kind.StandardPriority() : option.Priority;
                var items = new List<MenuEntry>
                {
                    MenuEntry.Item("알림 받기", $"notice:{kind}.enabled", option.Enabled),
                    MenuEntry.Item("노트북에서 경고음·음성", $"notice:{kind}.sound", option.Sound),
                    MenuEntry.Separator()
                };
                items.AddRange(NoticeInfo.PriorityNames.Select((name, i) => MenuEntry.Item("휴대폰 중요도 · " + name, $"notice:{kind}.{i + 1}", level == i + 1)));
                yield return MenuEntry.Sub(kind.Title(), items);
            }
            yield return MenuEntry.Separator();
            yield return MenuEntry.Item("같은 경고 5분간 중복 방지", "toggle:dedupe", settings.Deduplicate);
            yield return MenuEntry.Item("야간 무음 (22시~07시)", "toggle:quiet", settings.Quiet);
            yield return MenuEntry.Note("보호 작동·복구 실패는 야간 무음 제외");
        }

        private IEnumerable<MenuEntry> AutoMenu()
        {
            yield return MenuEntry.Item("아래 앱이 실행 중이면 자동으로 켜기", "toggle:auto", settings.AutoMode);
            yield return MenuEntry.Separator();
            foreach (var trigger in settings.Triggers) yield return MenuEntry.Item(trigger.Name, "trigger:on." + trigger.Id, trigger.Enabled, settings.AutoMode);
            yield return MenuEntry.Separator();
            var running = ProcessMonitor.WindowedApps().Where(n => !settings.Triggers.Any(t => t.ProcessNames.Contains(n, StringComparer.OrdinalIgnoreCase))).ToList();
            var add = running.Select(n => MenuEntry.Item(n, "addapp:" + n)).ToList();
            if (add.Count > 0) { add.Insert(0, MenuEntry.Note("지금 실행 중인 앱")); add.Add(MenuEntry.Separator()); }
            add.Add(MenuEntry.Item("프로그램 파일에서 찾기…", "addfile"));
            yield return MenuEntry.Sub("앱 추가", add);
            var custom = settings.Triggers.Where(t => !t.BuiltIn).ToList();
            if (custom.Count > 0) yield return MenuEntry.Sub("목록에서 빼기", custom.Select(t => MenuEntry.Item(t.Name, "trigger:drop." + t.Id)));
            yield return MenuEntry.Separator();
            yield return MenuEntry.Note("대상이 모두 끝나면 자동으로 꺼집니다");
            yield return MenuEntry.Note("손으로 끄면 대상이 끝날 때까지 다시 켜지 않습니다");
        }

        // ---- 끝내기 ----

        /// <summary>종료·로그아웃 어느 쪽이든 한 번만, 돌아가기 전에 덮개 설정을 되돌린다.</summary>
        public void End()
        {
            if (ended) return;
            ended = true;
            timer.Stop();
            engine.Shutdown();
            tray.Visible = false;
            bar.Dispose();
        }

        /// <summary>메뉴에서 종료를 골랐다. 되돌리지 못했으면 말없이 사라지지 않고 할 일을 알린다.</summary>
        private void Leave()
        {
            End();
            if (engine.NeedsRecovery)
                Dialogs.Alert("덮개 설정을 되돌리지 못했습니다", "덮개를 닫아도 잠들지 않을 수 있습니다. 제어판 → 전원 옵션 → '덮개를 닫으면 수행되는 작업 선택'에서 '절전'으로 바꿔 주세요. 다음에 로그인할 때 한 번 더 되돌려 봅니다.");
            Quit();
        }

        private void Quit()
        {
            End();
            Application.Current.Shutdown();
            ui.BeginInvokeShutdown(DispatcherPriority.Background);
        }

        public void Dispose()
        {
            End();
            tray.Icon?.Dispose();
            tray.Dispose();
            messages.Dispose();
            power.Dispose();
        }
    }
}
