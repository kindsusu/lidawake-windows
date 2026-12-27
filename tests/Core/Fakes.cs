using System;
using System.Collections.Generic;
using System.Linq;
using LidAwake.Core;

namespace LidAwake.CoreTests
{
    /// <summary>메모리에만 있는 전원 구성표. 실제 전원 설정은 건드리지 않는다.</summary>
    internal sealed class FakeLid : ILidSettings
    {
        public Guid Active = Guid.NewGuid();
        public readonly Dictionary<Guid, uint[]> Schemes = new Dictionary<Guid, uint[]>();
        public readonly List<string> Writes = new List<string>();
        public bool AllowWrite = true, AllowApply = true, Readable = true, Known = true;
        public bool BlockAC, BlockDC;
        public int Applied;

        public FakeLid(uint ac = 1, uint dc = 1) { Schemes[Active] = new[] { ac, dc }; }
        public uint AC { get => Schemes[Active][0]; set => Schemes[Active][0] = value; }
        public uint DC { get => Schemes[Active][1]; set => Schemes[Active][1] = value; }

        public Guid? ActiveScheme() => Known ? Active : (Guid?)null;
        public bool SchemeExists(Guid scheme) => Schemes.ContainsKey(scheme);
        public uint? Read(Guid scheme, PowerSide side) => Readable && Schemes.TryGetValue(scheme, out var v) ? v[(int)side] : (uint?)null;
        public bool Write(Guid scheme, PowerSide side, uint value)
        {
            Writes.Add($"{side}={value}");
            if (AllowWrite) Schemes[scheme][(int)side] = value;
            return AllowWrite;
        }
        public bool Apply(Guid scheme) { if (!AllowApply || scheme != Active) return false; Applied++; return true; }
        public bool BlockedByPolicy(PowerSide side) => side == PowerSide.AC ? BlockAC : BlockDC;
    }

    /// <summary>디스크를 대신한다. 저장된 기록으로 새 LidLease를 만들면 앱을 다시 실행한 것과 같다.</summary>
    internal sealed class FakeDisk
    {
        public List<LidRecord> Records = new List<LidRecord>();
        public bool AllowSave = true;
        public LidLease Open(ILidSettings lid) => new LidLease(lid, Records, records =>
        {
            if (!AllowSave) return false;
            Records = records.ToList();
            return true;
        });
    }

    internal sealed class MemoryStore : ITextStore
    {
        public readonly Dictionary<string, string> Files = new Dictionary<string, string>();
        public string? Read(string name) => Files.TryGetValue(name, out var text) ? text : null;
        public bool Write(string name, string text) { Files[name] = text; return true; }
        public void Delete(string name) => Files.Remove(name);
    }

    internal sealed class FakePower : IPowerHost
    {
        public BatteryState? State = new BatteryState { Percent = 80, OnAC = true };
        public LidPosition Position = LidPosition.Open;
        public bool External, Remote, AllowHold = true, Held, Display;
        /// <summary>다른 앱의 잠자기 방지 요청. 알 수 없으면 null</summary>
        public bool? Others = false;
        public int Pulses;
        public readonly List<uint> Slept = new List<uint>();

        public bool HasLid { get; set; } = true;
        public bool ModernStandby { get; set; }
        public BatteryState? Battery() => State;
        public LidPosition Lid() => Position;
        public bool HasExternalDisplay() => External;
        public bool IsRemoteSession() => Remote;
        public bool Hold(bool display) { if (!AllowHold) return false; Held = true; Display = display; return true; }
        public void Release() { Held = false; Display = false; }
        public void Pulse(bool display) => Pulses++;
        public bool? Holding() => Held ? true : Others;
        public void Sleep(uint action) => Slept.Add(action);

        public void Set(int? percent, bool onAC) => State = new BatteryState { Percent = percent, OnAC = onAC };
    }

    /// <summary>엔진 하나와 그 주변을 묶은 가짜 노트북. 시간은 손으로 흘린다.</summary>
    internal sealed class Laptop
    {
        private sealed class Later : IDisposable
        {
            public DateTime Due; public Action Run = () => { }; public bool Done;
            public void Dispose() => Done = true;
        }

        public DateTime Now = new DateTime(2026, 6, 15, 3, 0, 0, DateTimeKind.Utc);
        public readonly FakeLid Lid;
        public readonly FakeDisk Disk = new FakeDisk();
        public readonly FakePower Power = new FakePower();
        public readonly MemoryStore Store = new MemoryStore();
        public readonly Settings Settings = new Settings { AutoMode = false, Introduced = true };
        public readonly List<NoticeMessage> Notices = new List<NoticeMessage>();
        public readonly HashSet<JobIdentity> Running = new HashSet<JobIdentity>();
        public UsageLog Usage;
        public Engine Engine;
        public int Saves, Detections;
        private readonly List<Later> later = new List<Later>();

        public Laptop(uint ac = 1, uint dc = 1)
        {
            Lid = new FakeLid(ac, dc);
            Usage = new UsageLog(Store, Now);
            Engine = Boot();
        }

        /// <summary>저장된 파일과 전원 설정은 그대로 두고 앱만 새로 띄운다. 강제 종료 뒤 재실행과 같다.</summary>
        public Engine Boot()
        {
            later.Clear();
            Power.Held = false;
            Usage = new UsageLog(Store, Now);
            Engine = new Engine(Settings, () => Saves++, Power, Disk.Open(Lid), Usage, Running.Contains, () => Now, (delay, run) =>
            {
                var item = new Later { Due = Now + delay, Run = run };
                later.Add(item);
                return item;
            });
            Engine.Notified += Notices.Add;
            Engine.DetectRequested += () => Detections++;
            Engine.Start();
            return Engine;
        }

        public void Pass(TimeSpan time)
        {
            var end = Now + time;
            while (later.Where(l => !l.Done && l.Due <= end).OrderBy(l => l.Due).FirstOrDefault() is Later item)
            {
                if (item.Due > Now) Now = item.Due;
                item.Done = true; item.Run();
            }
            Now = end;
        }

        /// <summary>노트북이 잠들어 있던 시간. 그동안 예약한 일은 멈춰 있다가 깨어난 뒤 한꺼번에 실행된다.</summary>
        public void Sleep(TimeSpan time)
        {
            Now += time;
            foreach (var item in later.Where(l => !l.Done && l.Due <= Now).ToList()) { item.Done = true; item.Run(); }
        }

        /// <summary>실제 앱처럼 15초마다 확인하며 시간을 보낸다.</summary>
        public void Run(double minutes)
        {
            var end = Now.AddMinutes(minutes);
            while (Now < end) { Pass(TimeSpan.FromSeconds(15)); Engine.Tick(); }
        }

        public void CloseLid() { Power.Position = LidPosition.Closed; Engine.LidChanged(); }
        public void OpenLid() { Power.Position = LidPosition.Open; Engine.LidChanged(); }
        public int Count(NoticeKind kind) => Notices.Count(n => n.Kind == kind);
    }
}
