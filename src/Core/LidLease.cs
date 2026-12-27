using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace LidAwake.Core
{
    /// <summary>Windows 전원 구성표의 덮개 동작 값을 읽고 쓰는 창구. 시험에서는 메모리 구현으로 바꾼다.</summary>
    public interface ILidSettings
    {
        Guid? ActiveScheme();
        bool SchemeExists(Guid scheme);
        uint? Read(Guid scheme, PowerSide side);
        bool Write(Guid scheme, PowerSide side, uint value);
        /// <summary>이미 활성인 구성표의 바뀐 값을 적용한다. 활성 구성표가 아니면 전환하지 말고 false를 돌려준다.</summary>
        bool Apply(Guid scheme);
        /// <summary>회사 정책(그룹 정책)이 이 값을 덮어쓰고 있는가.</summary>
        bool BlockedByPolicy(PowerSide side);
    }

    /// <summary>앱이 바꾼 값 하나. 원래 값과 구성표를 함께 적어 두어 비정상 종료 뒤에도 되돌린다.</summary>
    [DataContract]
    public sealed class LidRecord
    {
        [DataMember] public Guid Scheme { get; set; }
        [DataMember] public PowerSide Side { get; set; }
        [DataMember] public uint Original { get; set; }

        public bool Valid => Scheme != Guid.Empty && Original >= LidAction.Sleep && Original <= LidAction.ShutDown
            && (Side == PowerSide.AC || Side == PowerSide.DC);
    }

    public struct LidWant
    {
        public bool AC, DC;
        public static readonly LidWant None = default;
        public bool Any => AC || DC;
        public bool Has(PowerSide side) => side == PowerSide.AC ? AC : DC;
    }

    public enum LidEffect
    {
        Unknown,
        /// <summary>덮개를 닫으면 Windows가 원래 동작(절전 등)을 한다.</summary>
        Normal,
        /// <summary>이 앱이 바꿔 둔 '아무 것도 안 함'.</summary>
        Held,
        /// <summary>사용자나 다른 프로그램이 정한 '아무 것도 안 함'. 이 앱은 되돌리지 않는다.</summary>
        External,
        /// <summary>회사 정책이 값을 정하고 있어 바꿀 수 없다.</summary>
        Blocked
    }

    /// <summary>
    /// 덮개 동작 값의 소유권. 앱이 직접 '아무 것도 안 함'으로 바꾼 값만 되돌린다.
    /// 처음부터 '아무 것도 안 함'이던 값, 그 사이 사용자가 바꾼 값, 읽을 수 없는 값은 건드리지 않는다.
    /// </summary>
    public sealed class LidLease
    {
        private const int MaxAttempts = 3;
        private readonly ILidSettings system;
        private readonly Func<IReadOnlyList<LidRecord>, bool> remember;
        private readonly List<LidRecord> records;
        /// <summary>유지하는 동안 사용자가 직접 바꾼 값. 새로 켤 때까지 다시 덮어쓰지 않는다.</summary>
        private readonly HashSet<string> yielded = new HashSet<string>();
        private bool pendingApply;
        private int attempts;

        /// <param name="remember">바꾸기 전에 디스크에 남긴다. 저장하지 못하면 false를 돌려주고, 그러면 값을 바꾸지 않는다.</param>
        public LidLease(ILidSettings system, IEnumerable<LidRecord>? saved, Func<IReadOnlyList<LidRecord>, bool> remember)
        {
            this.system = system;
            this.remember = remember;
            records = (saved ?? Enumerable.Empty<LidRecord>()).Where(r => r != null && r.Valid).ToList();
            // 값은 되돌렸지만 적용 전에 앱이 죽었을 수 있다. 남은 기록이 있으면 한 번 적용해 둔다.
            pendingApply = records.Count > 0;
        }

        public bool Owned => records.Count > 0;
        /// <summary>되돌리기를 확인하지 못했다. 화면에 '꺼짐'으로 보이면 안 된다.</summary>
        public bool Restoring { get; private set; }

        private static string Key(Guid scheme, PowerSide side) => scheme.ToString("N") + (int)side;
        private LidRecord? Find(Guid scheme, PowerSide side) => records.Find(r => r.Scheme == scheme && r.Side == side);

        private bool Save()
        {
            try { return remember(records.ToArray()); }
            catch (Exception) { return false; }
        }

        private void Drop(LidRecord record) { records.Remove(record); Save(); }

        /// <summary>원하는 상태로 맞춘다. 자동 시도는 세 번까지이고 force면 처음부터 다시 센다.</summary>
        public bool Reconcile(LidWant want, bool force = false)
        {
            if (force) { attempts = 0; yielded.Clear(); }
            if (!want.Any) yielded.Clear();
            var scheme = system.ActiveScheme();
            var mayWrite = attempts < MaxAttempts;
            bool wrote = false, touchedActive = false, released = true, acquired = true;

            var restored = new List<LidRecord>();
            foreach (var record in records.ToArray())
            {
                // 활성 구성표를 읽지 못한 동안에는 원하는 쪽 값을 성급히 되돌리지 않는다.
                if (want.Has(record.Side) && (scheme == null || record.Scheme == scheme)) continue;
                var value = system.Read(record.Scheme, record.Side);
                if (value == null)
                {
                    if (system.SchemeExists(record.Scheme)) released = false; else Drop(record);
                    continue;
                }
                if (value != LidAction.DoNothing) { Drop(record); continue; }
                if (!mayWrite) { released = false; continue; }
                wrote = true;
                system.Write(record.Scheme, record.Side, record.Original);
                if (system.Read(record.Scheme, record.Side) != record.Original) { released = false; continue; }
                restored.Add(record);
                if (record.Scheme == scheme) touchedActive = true;
            }

            if (want.Any && scheme == null) acquired = false;
            if (want.Any && scheme != null)
            {
                foreach (var side in new[] { PowerSide.AC, PowerSide.DC })
                {
                    if (!want.Has(side)) continue;
                    if (system.BlockedByPolicy(side)) { acquired = false; continue; }
                    var value = system.Read(scheme.Value, side);
                    if (value == null) { acquired = false; continue; }
                    var held = Find(scheme.Value, side);
                    if (held != null)
                    {
                        if (value == LidAction.DoNothing) continue;
                        yielded.Add(Key(scheme.Value, side));
                        Drop(held);
                        acquired = false;
                        continue;
                    }
                    if (value == LidAction.DoNothing) continue;
                    if (!mayWrite || value > LidAction.ShutDown || yielded.Contains(Key(scheme.Value, side)))
                    {
                        acquired = false;
                        continue;
                    }
                    // 원래 값을 디스크에 남긴 뒤에만 바꾼다.
                    var fresh = new LidRecord { Scheme = scheme.Value, Side = side, Original = value.Value };
                    records.Add(fresh);
                    if (!Save()) { records.Remove(fresh); Save(); acquired = false; continue; }
                    wrote = true;
                    system.Write(scheme.Value, side, LidAction.DoNothing);
                    var after = system.Read(scheme.Value, side);
                    if (after == LidAction.DoNothing) { touchedActive = true; continue; }
                    if (after != null) Drop(fresh);
                    acquired = false;
                }
            }

            // 활성 구성표를 읽지 못했으면 되돌린 값이 적용됐는지 알 수 없다. 다음에 읽힐 때 적용한다.
            if (scheme == null) pendingApply |= restored.Count > 0;
            else if (touchedActive || pendingApply) pendingApply = !system.Apply(scheme.Value);
            if (pendingApply) { if (want.Any) acquired = false; else released = false; }
            // 되돌린 값이 적용된 것까지 확인한 뒤 기록을 지운다.
            if (scheme != null)
                foreach (var record in restored)
                    if (record.Scheme != scheme || !pendingApply) Drop(record);

            Restoring = !want.Any && !released;
            var ok = released && acquired;
            if (ok) attempts = 0; else if (wrote || pendingApply) attempts++;
            return ok;
        }

        public LidEffect Effect(PowerSide side)
        {
            var scheme = system.ActiveScheme();
            if (scheme == null) return LidEffect.Unknown;
            if (system.BlockedByPolicy(side)) return LidEffect.Blocked;
            var value = system.Read(scheme.Value, side);
            if (value == null) return LidEffect.Unknown;
            if (value != LidAction.DoNothing) return LidEffect.Normal;
            if (Find(scheme.Value, side) == null) return LidEffect.External;
            return pendingApply ? LidEffect.Unknown : LidEffect.Held;
        }

        /// <summary>이 앱이 바꾸기 전의 덮개 동작. 바꾸지 않았으면 null.</summary>
        public uint? Original(PowerSide side)
        {
            var scheme = system.ActiveScheme();
            return scheme == null ? null : Find(scheme.Value, side)?.Original;
        }

        public uint? Current(PowerSide side)
        {
            var scheme = system.ActiveScheme();
            return scheme == null ? null : system.Read(scheme.Value, side);
        }
    }
}
