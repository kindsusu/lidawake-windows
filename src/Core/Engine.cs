using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace LidAwake.Core
{
    public struct BatteryState
    {
        /// <summary>읽지 못했으면 null</summary>
        public int? Percent;
        public bool OnAC;
    }

    /// <summary>Windows 전원 기능. 시험에서는 모의 구현으로 바꾼다. 모든 호출은 화면 스레드에서 하므로 오래 걸리면 안 된다.</summary>
    public interface IPowerHost
    {
        /// <summary>배터리가 없는 PC면 null</summary>
        BatteryState? Battery();
        LidPosition Lid();
        bool HasLid { get; }
        /// <summary>S0 저전력 대기(모던 스탠바이) 방식인가</summary>
        bool ModernStandby { get; }
        /// <summary>확인할 수 없으면 true. 외부 화면을 쓰는 중일 수 있으면 잠재우지 않는다.</summary>
        bool HasExternalDisplay();
        bool IsRemoteSession();
        /// <summary>잠자기 방지를 요청한다. 이미 요청 중이면 화면 유지 여부만 바꾼다. 실패하면 이전 요청을 그대로 둔다.</summary>
        bool Hold(bool display);
        void Release();
        /// <summary>유휴 시간을 다시 0으로 돌린다.</summary>
        void Pulse(bool display);
        /// <summary>시스템 전체에 잠자기 방지 요청이 남아 있는가. 이 앱의 요청을 푼 뒤에만 뜻이 있다. 모르면 null</summary>
        bool? Holding();
        void Sleep(uint action);
    }

    public enum StartResult { Started, Travel, Restoring, Protected, Failed }

    /// <summary>
    /// 켜고 끄는 결정을 모두 맡는다. 화면·감지·알림 전송은 바깥에서 하고 결과만 이곳에 넘긴다. 화면 스레드에서만 부른다.
    /// </summary>
    public sealed class Engine
    {
        private const string AutoEnded = "자동 켜기 대상 종료";
        private static readonly TimeSpan TimerNotice = TimeSpan.FromMinutes(10);

        private readonly Settings settings;
        private readonly Action save;
        private readonly IPowerHost power;
        private readonly LidLease lease;
        private readonly UsageLog usage;
        private readonly Func<JobIdentity, bool> isRunning;
        private readonly Func<DateTime> utcNow;
        private readonly Func<TimeSpan, Action, IDisposable> after;

        private readonly NoticePolicy notices = new NoticePolicy();
        private readonly ForecastWarning forecast = new ForecastWarning();
        private readonly HeatTracker heat = new HeatTracker();
        private List<JobIdentity> jobs = new List<JobIdentity>();
        private List<string> autoReasons = new List<string>();
        private DateTime? endsAt;
        private DateTime linkedAt;
        private int linkedCount;
        private bool autoStarted, suppressAuto, holdProblem, warnedTimer, warnedBattery, warnedHeat, wokeClosed;
        /// <summary>배터리 보호로 꺼져 자동 켜기를 멈췄다. 충전기를 연결하면 풀린다.</summary>
        private bool resumeOnAC;
        private bool? previousAC;
        private string? lastAutoOff;
        private string others = "";
        private bool othersWarning;
        private long generation;
        private IDisposable? pendingSleep;

        public Engine(Settings settings, Action save, IPowerHost power, LidLease lease, UsageLog usage,
                      Func<JobIdentity, bool> isRunning, Func<DateTime> utcNow, Func<TimeSpan, Action, IDisposable> after)
        {
            this.settings = settings; this.save = save; this.power = power; this.lease = lease; this.usage = usage;
            this.isRunning = isRunning; this.utcNow = utcNow; this.after = after;
        }

        /// <summary>화면에 보일 내용이 바뀌었을 수 있다.</summary>
        public event Action? Changed;
        /// <summary>자동 켜기 대상을 다시 확인해 ApplyAuto로 돌려 달라는 요청. 화면 스레드를 막지 않게 바깥에서 처리한다.</summary>
        public event Action? DetectRequested;
        public event Action<NoticeMessage>? Notified;

        public bool Active { get; private set; }
        public bool AutoStarted => autoStarted;
        public bool Travel => settings.Travel;
        public bool NeedsRecovery => lease.Restoring;
        public HeatLevel Heat => heat.Level;
        public IReadOnlyList<JobIdentity> Jobs => jobs;
        public DateTime? EndsAt => endsAt;

        public string? Cutoff
        {
            get
            {
                var b = power.Battery();
                return SessionPolicy.Cutoff(b != null && !b.Value.OnAC && b.Value.Percent < SessionPolicy.BatteryLimit,
                    heat.Level == HeatLevel.Hot, settings.BatteryGuard, settings.HeatGuard);
            }
        }

        private bool OnAC => power.Battery()?.OnAC ?? true;
        private PowerSide Side => OnAC ? PowerSide.AC : PowerSide.DC;
        private bool WantsLidNow => Active && settings.LidMode && (!settings.OnlyOnAC || OnAC);
        /// <summary>보호로 꺼질 때 덮개가 닫혀 있으면 어떻게 되는지. 원래 '아무 것도 안 함'이던 PC는 이 앱이 잠재우지 않는다.</summary>
        private string AfterCutoff
        {
            get
            {
                switch (lease.Effect(Side))
                {
                    case LidEffect.Held: case LidEffect.Normal: return "깨어있기가 꺼지고, 덮개가 닫혀 있으면 노트북이 잠듭니다.";
                    case LidEffect.External: return "깨어있기가 꺼집니다. Windows 덮개 설정이 '아무 것도 안 함'이라 덮개가 닫혀 있어도 노트북을 잠재우지는 않습니다.";
                    default: return "깨어있기가 꺼집니다. 덮개 설정을 확인하거나 바꿀 수 없어 노트북을 잠재우지 못할 수 있습니다.";
                }
            }
        }

        private LidWant Want => Active && settings.LidMode ? new LidWant { AC = true, DC = !settings.OnlyOnAC } : LidWant.None;

        /// <summary>
        /// 모던 스탠바이 노트북은 화면이 꺼지면 대기로 들어갈 수 있다. 덮개가 닫혀 화면이 보이지 않는 동안에만 화면 요청을 더한다.
        /// </summary>
        private bool WantsDisplay => settings.KeepDisplay
            || power.ModernStandby && WantsLidNow && power.Lid() == LidPosition.Closed && !power.HasExternalDisplay();

        /// <summary>
        /// '충전기 연결 중에만'인데 배터리로 덮개가 닫혀 있다. 원래라면 이미 잠들었어야 하므로 유지 요청을 놓고 잠재운다.
        /// </summary>
        private bool ShouldBeAsleep => Active && settings.LidMode && settings.OnlyOnAC && !OnAC && power.Lid() == LidPosition.Closed
            && !power.HasExternalDisplay() && !power.IsRemoteSession() && lease.Effect(PowerSide.DC) == LidEffect.Normal;

        // ---- 시작과 끝 ----

        /// <summary>지난 실행이 남긴 덮개 설정부터 되돌린다.</summary>
        public void Start()
        {
            if (lease.Owned)
            {
                SyncLid(true);
                if (!lease.Restoring) usage.Record("이전 실행에서 남은 덮개 설정 복구", utcNow());
            }
            previousAC = power.Battery()?.OnAC;
            if (settings.Travel) CheckOthers();
            SampleUsage();
            Changed?.Invoke();
        }

        public void Shutdown()
        {
            Stop();
            if (lease.Restoring) SyncLid(true);
        }

        public StartResult Activate(int? minutes = null, bool auto = false, IReadOnlyList<JobIdentity>? linked = null)
        {
            if (settings.Travel) return StartResult.Travel;
            if (lease.Restoring) return StartResult.Restoring;
            // 직접 켤 때도 보호 조건을 먼저 확인한다.
            if (Cutoff is string reason)
            {
                if (Active) Deactivate(reason, true); else Changed?.Invoke();
                return StartResult.Protected;
            }
            if (!power.Hold(settings.KeepDisplay))
            {
                holdProblem = true;
                usage.Record("잠자기 방지 요청 실패", utcNow());
                Changed?.Invoke();
                return StartResult.Failed;
            }
            CancelSleep();
            holdProblem = false;
            var now = utcNow();
            endsAt = minutes == null ? (DateTime?)null : now.AddMinutes(minutes.Value);
            warnedTimer = false;
            autoStarted = auto;
            resumeOnAC = false;
            if (!auto) { suppressAuto = false; autoReasons.Clear(); }
            jobs = linked?.ToList() ?? new List<JobIdentity>();
            linkedAt = now;
            linkedCount = jobs.Count;
            Active = true;
            SampleUsage();
            SyncLid(true);
            UpdateHold();
            usage.Record(jobs.Count > 0 ? $"작업 {jobs.Count}개 연결" : auto ? "자동 켜기" : minutes != null ? "타이머 시작" : "직접 켜기", now);
            Changed?.Invoke();
            return StartResult.Started;
        }

        public void Deactivate(string? reason = null, bool safety = false)
        {
            if (!Active) return;
            // 되돌리고 나면 알 수 없으므로 원래 덮개 동작을 먼저 읽는다.
            // '충전기 연결 중에만'이면 배터리 쪽 값은 바꾸지 않았으므로 지금 값이 곧 원래 동작이다.
            var side = Side;
            var effect = lease.Owned ? lease.Effect(side) : LidEffect.Unknown;
            var original = effect == LidEffect.Held ? lease.Original(side) : effect == LidEffect.Normal ? lease.Current(side) : null;
            Stop();
            if (settings.AutoMode && reason != AutoEnded) { suppressAuto = true; resumeOnAC = safety && reason == SessionPolicy.LowBattery; }
            var why = reason ?? "직접 끄기";
            var now = utcNow();
            usage.Record(why, now);
            if (reason != null) lastAutoOff = $"{now.ToLocalTime():HH:mm}에 꺼짐 · {reason}";
            if (safety) Notify(NoticeKind.Cutoff, "깨어있기 보호 작동", $"{why} 때문에 잠자기 방지를 해제합니다.", $"{why} 때문에 깨어있기를 끕니다");
            // 덮개가 닫힌 채 끝나면 Windows는 덮개 동작을 다시 하지 않으므로, 원래 하려던 절전을 이 앱이 이어서 한다.
            if (original != null) ScheduleSleep(safety ? SleepCause.Safety : SleepCause.Ended, original.Value);
            Changed?.Invoke();
        }

        private void Stop()
        {
            forecast.Reset();
            CancelSleep();
            power.Release();
            Active = false;
            autoStarted = false;
            endsAt = null;
            jobs.Clear();
            autoReasons.Clear();
            SyncLid(true);
            SampleUsage();
        }

        // ---- 전원과 덮개 ----

        private void SyncLid(bool force = false)
        {
            var before = lease.Restoring;
            lease.Reconcile(Want, force);
            if (!before && lease.Restoring)
            {
                usage.Record("덮개 설정 복구 실패", utcNow());
                Notify(NoticeKind.Restore, "깨어있기 복구 확인 필요",
                    "덮개 설정이 원래대로 돌아왔는지 확인할 수 없습니다. 노트북에서 복구를 다시 시도하세요.", "덮개 설정 복구를 확인하세요");
            }
            if (before && !lease.Restoring) usage.Record("덮개 설정 복구 확인", utcNow());
        }

        /// <summary>화면을 열 때 배터리·사용량을 새로 읽는다.</summary>
        public void Refresh() { SampleUsage(); if (settings.Travel) CheckOthers(); Changed?.Invoke(); }

        /// <summary>사용자가 '복구 다시 시도'를 눌렀다.</summary>
        public void Recover() { SyncLid(true); Changed?.Invoke(); }

        private void UpdateHold()
        {
            if (!Active) return;
            if (ShouldBeAsleep) { power.Release(); return; }
            wokeClosed = false;
            power.Hold(WantsDisplay);
        }

        private void CancelSleep()
        {
            generation++;
            pendingSleep?.Dispose();
            pendingSleep = null;
        }

        /// <summary>알림이 나갈 시간을 준 뒤 상태를 전부 다시 읽고, 조건이 그대로일 때만 잠재운다.</summary>
        private void ScheduleSleep(SleepCause cause, uint action)
        {
            if (power.Lid() != LidPosition.Closed || power.HasExternalDisplay()) return;
            CancelSleep();
            // 덮개를 열며 깨어난 직후에는 '열림' 알림이 늦게 올 수 있어, 알림을 끈 경우에도 3초는 기다린다.
            TrySleep(cause, action, generation, settings.WarnEnabled && NtfyTopic.Valid(settings.NtfyTopic) ? 8 : 3, 12);
        }

        private void TrySleep(SleepCause cause, uint action, long token, int seconds, int retries)
        {
            var due = utcNow().AddSeconds(seconds);
            pendingSleep = after(TimeSpan.FromSeconds(seconds), () =>
            {
                if (token != generation) return;
                pendingSleep = null;
                if (utcNow() - due > TimeSpan.FromSeconds(5))
                {
                    // 그 사이 노트북이 잠들었다 깨어났을 수 있다. 덮개를 막 열었는데 다시 재우지 않도록 '깨어남'·'덮개 열림' 알림을 기다린다.
                    TrySleep(cause, action, token, 3, retries);
                    return;
                }
                var busy = cause == SleepCause.Ended && power.Holding() != false;
                var check = new SleepCheck
                {
                    Scheduled = token, Current = generation, Active = Active,
                    Lid = power.Lid(), External = power.HasExternalDisplay(), Remote = power.IsRemoteSession(),
                    Effect = lease.Effect(Side),
                    CauseStillApplies = cause == SleepCause.Safety ? Cutoff != null
                        : cause == SleepCause.Ended ? !busy
                        : settings.LidMode && settings.OnlyOnAC && !OnAC
                };
                if (!SessionPolicy.SleepAllowed(cause, check))
                {
                    // 이 앱의 알림 소리도 나는 동안 잠자기를 막는다. 1분까지 다시 확인하고, 그래도 막혀 있으면 다른 앱의 요청으로 보고 둔다.
                    if (busy && retries > 0) TrySleep(cause, action, token, 5, retries - 1);
                    return;
                }
                // 덮개 동작이 '종료'였더라도 저장하지 않은 작업을 잃지 않게 절전으로 대신한다.
                power.Sleep(action == LidAction.Hibernate ? LidAction.Hibernate : LidAction.Sleep);
            });
        }

        public void LidChanged()
        {
            if (power.Lid() != LidPosition.Closed) CancelSleep();
            UpdateHold();
            Changed?.Invoke();
        }

        /// <summary>절전에서 깨어났다.</summary>
        public void Woke()
        {
            CancelSleep();
            // 덮개가 닫힌 채 예약 작업 등으로 깨어났다면 다시 재우는 일은 Windows에 맡긴다.
            wokeClosed = ShouldBeAsleep;
            Tick();
        }

        /// <param name="throttled">열로 성능을 낮추는 중인지. 읽지 못하면 null</param>
        public void FeedHeat(bool? throttled)
        {
            var before = heat.Level;
            if (heat.Feed(throttled, utcNow()) != before) Tick();
        }

        /// <summary>15초마다, 그리고 전원·구성표가 바뀔 때 부른다.</summary>
        public void Tick()
        {
            var now = utcNow();
            if (Active)
            {
                if (Cutoff is string reason) { Deactivate(reason, true); return; }
                if (endsAt <= now) { Deactivate("시간 종료"); return; }
                if (jobs.Count > 0)
                {
                    var count = jobs.Count;
                    jobs = jobs.Where(isRunning).ToList();
                    if (jobs.Count == 0)
                    {
                        var seconds = Math.Max(0, (int)(now - linkedAt).TotalSeconds);
                        var time = seconds < 60 ? $"{seconds}초" : $"{seconds / 60}분 {seconds % 60}초";
                        var total = linkedCount;
                        Notify(NoticeKind.Jobs, "연결한 작업 종료",
                            $"작업 {total}개가 모두 종료됐습니다. 연결 후 {time} 경과. 성공 여부는 작업 결과를 확인하세요.", "연결한 작업이 모두 종료됐습니다");
                        Deactivate("연결한 작업 모두 완료");
                        return;
                    }
                    if (count != jobs.Count) usage.Record($"작업 완료 · {jobs.Count}개 남음", now);
                }
                if (endsAt != null && !warnedTimer && endsAt.Value - now <= TimerNotice)
                {
                    warnedTimer = true;
                    usage.Record("타이머 종료 10분 전", now);
                    Notify(NoticeKind.Timer, "깨어있기 종료 예정", "10분 안에 종료됩니다. 메뉴에서 15분 또는 30분 연장할 수 있습니다.", "깨어있기가 10분 안에 종료됩니다");
                }
                CheckWarnings();
                if (!ShouldBeAsleep) power.Pulse(WantsDisplay);
            }
            var battery = power.Battery();
            var unplugged = Active && settings.LidMode && settings.OnlyOnAC && previousAC == true && battery?.OnAC == false;
            if (battery != null) previousAC = battery.Value.OnAC;
            SyncLid();
            UpdateHold();
            if (unplugged && lease.Effect(PowerSide.DC) == LidEffect.Normal)
                Notify(NoticeKind.Unplug, "충전기 분리", "덮개 유지가 해제됐습니다. 덮개를 닫으면 잠들 수 있습니다.", "충전기가 분리되어 덮개 유지가 해제됐습니다");
            // 충전기를 먼저 빼고 외부 화면을 나중에 뺄 수 있어, 빠지는 순간이 아니라 지금 상태로 판단한다.
            if (ShouldBeAsleep && !wokeClosed && pendingSleep == null) ScheduleSleep(SleepCause.Unplugged, lease.Current(PowerSide.DC) ?? LidAction.Sleep);
            SampleUsage();
            if (Active && settings.BatteryGuard && forecast.ShouldSend(usage.MinutesToLimit))
                Notify(NoticeKind.Estimate, "배터리 사용 시간 예측", $"최근 소모량 기준 {SessionPolicy.BatteryLimit}%까지 약 {usage.MinutesToLimit}분 남았습니다.",
                    $"배터리 {SessionPolicy.BatteryLimit}퍼센트까지 약 {usage.MinutesToLimit}분 남았습니다");
            if (settings.Travel) CheckOthers();
            RequestDetection();
            Changed?.Invoke();
        }

        private void SampleUsage()
        {
            var b = power.Battery();
            usage.Take(Active, b?.Percent, b?.OnAC ?? true, utcNow());
        }

        private void CheckWarnings()
        {
            if (power.Battery() is BatteryState b && settings.BatteryGuard)
            {
                if (b.OnAC || b.Percent > SessionPolicy.BatteryWarning) warnedBattery = false;
                else if (!warnedBattery && b.Percent >= SessionPolicy.BatteryLimit)
                {
                    warnedBattery = true;
                    Notify(NoticeKind.Battery, $"깨어있기: 배터리 {b.Percent}%",
                        $"배터리가 {SessionPolicy.BatteryLimit}% 아래로 내려가면 {AfterCutoff} 충전기를 연결하면 계속 켜져 있습니다.",
                        $"배터리 {b.Percent}퍼센트. 곧 깨어있기가 꺼집니다");
                }
            }
            if (!settings.HeatGuard) return;
            if (heat.Level == HeatLevel.Normal) warnedHeat = false;
            else if (heat.Level == HeatLevel.Warm && !warnedHeat)
            {
                warnedHeat = true;
                Notify(NoticeKind.Heat, "깨어있기: 노트북이 뜨거워지는 중",
                    $"열 때문에 성능이 낮아지고 있습니다. 2분 넘게 이어지면 {AfterCutoff} 가방 속이라면 꺼내 두세요.",
                    "노트북이 뜨거워지고 있습니다. 계속되면 깨어있기가 꺼집니다");
            }
        }

        private void Notify(NoticeKind kind, string title, string message, string speech)
        {
            var option = settings.Notice(kind);
            var now = utcNow();
            var delivery = notices.Decide(kind, settings.WarnEnabled && option.Enabled, settings.SoundEnabled && option.Sound,
                option.Priority, settings.Deduplicate, settings.Quiet, now, now.ToLocalTime().Hour);
            if (delivery != null) Notified?.Invoke(new NoticeMessage(kind, title, message, speech, delivery));
        }

        // ---- 자동 켜기 ----

        public void RequestDetection()
        {
            if (Active && !autoStarted) return;
            if (!settings.AutoMode || settings.Travel) ApplyAuto(new string[0]); else DetectRequested?.Invoke();
        }

        /// <param name="hits">지금 실행 중인 대상의 이름. 확인하지 못했으면 부르지 않는다.</param>
        public void ApplyAuto(IReadOnlyList<string> hits)
        {
            if (!settings.AutoMode || settings.Travel) hits = new string[0];
            if (hits.Count == 0)
            {
                suppressAuto = resumeOnAC = false;
                if (Active && autoStarted) Deactivate(AutoEnded);
                return;
            }
            if (Active)
            {
                if (autoStarted && !autoReasons.SequenceEqual(hits)) { autoReasons = hits.ToList(); Changed?.Invoke(); }
                return;
            }
            // 잔량 표시가 기준을 오르내리며 켜고 끄기를 되풀이하지 않게, 잔량이 아니라 충전기 연결로만 푼다.
            if (resumeOnAC && OnAC) suppressAuto = resumeOnAC = false;
            if (suppressAuto || lease.Restoring || Cutoff != null) return;
            autoReasons = hits.ToList();
            if (Activate(auto: true) != StartResult.Started) autoReasons.Clear();
        }

        /// <summary>직접 켠 상태를 자동 감지에 넘긴다. 대상이 없으면 곧 꺼진다.</summary>
        public void ReturnToAuto()
        {
            if (!Active || autoStarted || !settings.AutoMode || settings.Travel || lease.Restoring) return;
            if (Cutoff != null) { Tick(); return; }
            jobs.Clear();
            endsAt = null;
            autoStarted = true;
            suppressAuto = false;
            usage.Record("자동 감지로 전환", utcNow());
            RequestDetection();
            Changed?.Invoke();
        }

        private void KeepManually() { autoStarted = false; autoReasons.Clear(); }

        // ---- 사용자가 바꾸는 값 ----

        public bool Extend(int minutes)
        {
            var end = Active && !settings.Travel ? SessionPolicy.Extended(endsAt, minutes, utcNow()) : null;
            if (end == null) return false;
            endsAt = end;
            warnedTimer = false;
            usage.Record($"타이머 {minutes}분 연장", utcNow());
            Changed?.Invoke();
            return true;
        }

        public void SetTravel(bool on)
        {
            if (settings.Travel == on) return;
            settings.Travel = on;
            save();
            if (on) { Stop(); CheckOthers(); usage.Record("이동 모드 시작", utcNow()); }
            else
            {
                CancelSleep();
                suppressAuto = resumeOnAC = false;
                others = "";
                othersWarning = false;
                usage.Record("이동 모드 해제", utcNow());
                RequestDetection();
            }
            Changed?.Invoke();
        }

        private void CheckOthers()
        {
            var effect = lease.Effect(Side);
            var holding = power.Holding();
            othersWarning = true;
            if (effect == LidEffect.External) others = "Windows 덮개 설정이 '아무 것도 안 함'이라 덮개를 닫아도 잠들지 않습니다.";
            else if (effect == LidEffect.Unknown || effect == LidEffect.Blocked || holding == null) others = "덮개 설정이나 다른 앱의 상태를 확인할 수 없습니다.";
            else if (holding == true) others = "다른 앱이 잠자기를 막고 있습니다.";
            else { others = "다른 앱의 잠자기 방지 요청이 감지되지 않았습니다."; othersWarning = false; }
        }

        public void SetLidMode(bool on) { settings.LidMode = on; save(); SyncLid(true); UpdateHold(); Changed?.Invoke(); }
        public void SetOnlyOnAC(bool on) { settings.OnlyOnAC = on; save(); SyncLid(true); UpdateHold(); Changed?.Invoke(); }
        public void SetBatteryGuard(bool on) { settings.BatteryGuard = on; save(); Tick(); }
        public void SetHeatGuard(bool on) { settings.HeatGuard = on; save(); Tick(); }

        /// <summary>요청을 바꾸지 못하면 설정도 그대로 두고 false를 돌려준다.</summary>
        public bool SetDisplay(bool on)
        {
            var old = settings.KeepDisplay;
            settings.KeepDisplay = on;
            var ok = !Active || power.Hold(WantsDisplay);
            if (!ok) settings.KeepDisplay = old;
            save();
            Changed?.Invoke();
            return ok;
        }

        public void SetAutoMode(bool on)
        {
            settings.AutoMode = on;
            save();
            if (!on && Active && autoStarted) { KeepManually(); usage.Record("자동 켜기 중단 · 현재 유지 계속", utcNow()); }
            RequestDetection();
            Changed?.Invoke();
        }

        public void SetSmart(bool on)
        {
            if (on && autoStarted) KeepManually();
            settings.Smart = on;
            if (on) settings.AutoMode = true;
            save();
            RequestDetection();
            Changed?.Invoke();
        }

        /// <summary>타이머와 연결한 작업, 배터리·발열 보호는 그대로 둔다.</summary>
        public bool ApplyProfile(string name)
        {
            var value = settings.Profile(name);
            if (value == null) return false;
            var smartBefore = settings.Smart;
            if (!SetDisplay(value.Display)) return false;
            settings.LidMode = value.Lid;
            settings.OnlyOnAC = value.OnlyAC;
            settings.AutoMode = value.Auto;
            settings.Smart = value.Smart;
            settings.LastProfile = name;
            save();
            if (Active && autoStarted && (!value.Auto || value.Smart != smartBefore)) KeepManually();
            usage.Record($"{name} 프로필 적용", utcNow());
            SyncLid(true);
            Tick();
            return true;
        }

        public void SaveProfile(string name)
        {
            if (!AwakeProfile.Names.Contains(name)) return;
            settings.Profiles[name] = settings.CurrentProfile();
            settings.LastProfile = name;
            save();
            usage.Record($"{name} 프로필 저장", utcNow());
            Changed?.Invoke();
        }

        public void ClearHistory() { usage.Clear(utcNow()); SampleUsage(); Changed?.Invoke(); }

        // ---- 화면 ----

        public PanelData Snapshot()
        {
            var now = utcNow();
            var d = new PanelData
            {
                Active = Active, Travel = settings.Travel, NeedsRecovery = lease.Restoring, Display = settings.KeepDisplay,
                Hotkeys = settings.Hotkeys, Smart = settings.Smart, Estimate = usage.Estimate, Today = usage.Today,
                History = usage.History.ToArray(), Jobs = jobs.Select(j => $"{j.Name} · {j.Pid}").ToArray(), OtherAwake = others,
                Mode = !Active ? SessionMode.Off : jobs.Count > 0 ? SessionMode.Jobs : endsAt != null ? SessionMode.Timer
                    : autoStarted ? SessionMode.Auto : SessionMode.Manual,
                Profile = settings.LastProfile != "" && settings.CurrentProfile().Equals(settings.Profile(settings.LastProfile))
                    ? settings.LastProfile : "사용자 설정",
                ProfileSummaries = AwakeProfile.Names.ToDictionary(n => n, n => settings.Profile(n)!.Summary)
            };
            var battery = power.Battery();
            d.Protection = string.Join(" · ",
                battery == null ? "배터리 없음" : settings.BatteryGuard ? $"{SessionPolicy.BatteryLimit}% 미만이면 끔" : "배터리 보호 안 함",
                !settings.HeatGuard ? "발열 보호 안 함" : heat.Level == HeatLevel.Unsupported ? "발열 지원 안 됨" : "뜨거우면 끔");
            d.ProtectionDetail = (battery == null ? "이 PC에는 배터리가 없습니다."
                    : settings.BatteryGuard ? $"배터리가 {SessionPolicy.BatteryLimit}% 아래로 내려가면 깨어있기를 끕니다." : "배터리 보호를 꺼 두었습니다.") + "\n"
                + (!settings.HeatGuard ? "발열 보호를 꺼 두었습니다." : heat.Level == HeatLevel.Unsupported ? "발열 보호는 이 노트북에서 쓸 수 없습니다."
                    : $"열 때문에 느려진 상태가 {HeatTracker.HotAfter.TotalMinutes:0}분 이어지면 깨어있기를 끕니다.");
            if (Active && autoStarted)
                d.AutoReason = autoReasons.Count == 0 ? "감지 중" : string.Join(", ", autoReasons) + (settings.Smart ? " · 활동 추정" : " 실행 중");
            else if (!Active)
                d.AutoReason = suppressAuto && settings.AutoMode ? resumeOnAC ? "배터리 부족으로 꺼짐 · 충전기를 연결하면 자동 켜기 재개"
                        : "현재 감지 대상이 끝날 때까지 자동 켜기 일시 중지"
                    : lastAutoOff ?? "";
            if (endsAt != null)
            {
                var minutes = Math.Max(0, (int)Math.Ceiling((endsAt.Value - now).TotalMinutes));
                d.TimeLeft = UsageLog.Duration(minutes);
                if (settings.ShowTime) d.TrayTime = minutes < 100 ? minutes.ToString(CultureInfo.InvariantCulture) : $"{(minutes + 59) / 60}h";
                if (settings.ShowTime) d.BarTime = $"{minutes / 60}:{minutes % 60:00}";
                var end = endsAt.Value.ToLocalTime();
                d.EndLabel = (end.Date == now.ToLocalTime().Date ? $"{end:HH:mm}" : $"{end.Month}월 {end.Day}일 {end:HH:mm}")
                    + " 종료 예정" + (minutes <= 10 ? " · 곧 종료됩니다" : "");
            }

            const string closed = "덮개 닫아도 유지", open = "덮개 열어 두세요", stuck = "안 잠들 수 있음";
            var on = endsAt != null && settings.ShowTime ? d.TimeLeft + " 남음" : "켜짐";
            var effect = lease.Effect(Side);
            if (lease.Restoring) State(d, "설정 복구 필요", "덮개 설정이 되돌아왔는지 확인하지 못함", AwakeIcon.Warning, true, "설정 복구 필요", stuck);
            else if (settings.Travel) State(d, "이동 모드", "이 앱의 잠자기 방지 해제됨", AwakeIcon.Bag, othersWarning, "이동 모드", othersWarning ? stuck : "깨어있기 멈춤");
            else if (holdProblem) State(d, "잠자기 방지 실패", "다시 켜서 확인하세요", AwakeIcon.Warning, true, "확인 필요", "켜지지 않음");
            else if (Active && !power.HasLid) State(d, "잠자기 방지 중", "덮개가 없는 PC", AwakeIcon.Sun, false, on, "잠자기 방지");
            else if (Active && effect == LidEffect.External) State(d, "덮개 닫아도 유지", "Windows 설정이 이미 '아무 것도 안 함'", AwakeIcon.Sunrise, false, on, closed);
            else if (WantsLidNow && effect == LidEffect.Held) State(d, "덮개 닫아도 유지", "Windows 덮개 설정 확인됨", AwakeIcon.Sunrise, false, on, closed);
            else if (WantsLidNow && effect == LidEffect.Blocked) State(d, "덮개를 열어 둔 동안만 유지", "회사 정책 때문에 덮개 설정을 바꿀 수 없음", AwakeIcon.Warning, true, on, open);
            else if (WantsLidNow) State(d, "덮개 유지 확인 필요", "덮개 설정이 바뀌었거나 바꾸지 못함. 껐다가 다시 켜 보세요", AwakeIcon.Warning, true, on, open);
            else if (Active) State(d, "덮개를 열어 둔 동안만 유지", settings.LidMode ? "충전기를 연결해야 덮개 유지" : "덮개를 닫으면 잠들 수 있음", AwakeIcon.Sun, settings.LidMode, on, open);
            else if (effect == LidEffect.External && power.HasLid) State(d, "깨어있기 꺼짐", "Windows 설정 때문에 덮개를 닫아도 잠들지 않음", AwakeIcon.Moon, false, "꺼짐", "닫아도 안 잠듦");
            else if (effect == LidEffect.Unknown) State(d, "깨어있기 꺼짐", "Windows 덮개 설정을 확인할 수 없음", AwakeIcon.Warning, true, "꺼짐", "덮개 설정 모름");
            else if (effect == LidEffect.Normal && power.HasLid) d.BarDetail = "덮개 닫으면 멈춤";

            if (WantsLidNow && power.ModernStandby && battery?.OnAC == false)
            {
                d.Caution = "배터리로 쓰는 동안에는 Windows가 작업을 멈출 수 있습니다. 중요한 작업은 충전기를 연결하세요.";
                // 막대에는 이 안내가 보이지 않으므로 '닫아도 유지'라고 단정하지 않고 그림도 세모로 바꾼다.
                if (d.BarDetail == closed) { d.BarDetail = "닫으면 멈출 수도"; d.BarWarning = true; }
            }
            return d;
        }

        private static void State(PanelData d, string title, string detail, AwakeIcon icon, bool warning, string bar, string barDetail)
        {
            d.Title = title; d.Detail = detail; d.Icon = icon; d.Warning = warning; d.BarText = bar; d.BarDetail = barDetail; d.BarWarning = warning;
        }
    }
}
