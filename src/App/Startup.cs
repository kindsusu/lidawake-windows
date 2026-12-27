using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Security;
using LidAwake.Core;
using LidAwake.Native;
using Microsoft.Win32;

namespace LidAwake
{
    /// <summary>로그인할 때 자동 실행. 현재 사용자의 시작 프로그램 항목만 쓴다.</summary>
    internal static class LoginItem
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string Name = "LidAwake";
        public static string Command => "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"";

        public static bool Enabled
        {
            get
            {
                using (var run = Registry.CurrentUser.OpenSubKey(Run))
                    if (!(run?.GetValue(Name) is string)) return false;
                // 작업 관리자의 '시작 앱'에서 끄면 여기에 홀수로 시작하는 값이 남는다.
                using (var approved = Registry.CurrentUser.OpenSubKey(Approved))
                    return !(approved?.GetValue(Name) is byte[] state && state.Length > 0 && (state[0] & 1) == 1);
            }
        }

        public static bool Set(bool on)
        {
            try
            {
                using (var run = Registry.CurrentUser.CreateSubKey(Run))
                    if (on) run.SetValue(Name, Command); else run.DeleteValue(Name, false);
                using (var approved = Registry.CurrentUser.OpenSubKey(Approved, true)) approved?.DeleteValue(Name, false);
                return true;
            }
            catch (Exception e) when (e is UnauthorizedAccessException || e is SecurityException || e is IOException) { Log.Write("시작 프로그램 변경 실패", e); return false; }
        }

        /// <summary>exe를 옮겼으면 등록된 경로를 지금 위치로 고친다. 꺼 둔 항목은 다시 켜지 않는다.</summary>
        public static void Refresh()
        {
            try
            {
                using (var run = Registry.CurrentUser.OpenSubKey(Run, true))
                    if (run?.GetValue(Name) is string saved && saved != Command) run.SetValue(Name, Command);
            }
            catch (Exception e) when (e is UnauthorizedAccessException || e is SecurityException || e is IOException) { Log.Write("시작 프로그램 경로 갱신 실패", e); }
        }
    }

    /// <summary>
    /// 바꾼 덮개 설정의 원래 값을 디스크에 남긴다. 갑자기 재부팅돼도 다음 로그인 때 한 번 실행되어 되돌리도록 함께 예약한다.
    /// </summary>
    internal static class LeaseFile
    {
        public const string FileName = "lid-lease.json";
        private const string RunOnce = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
        private const string Name = "LidAwakeRestore";

        [DataContract]
        private sealed class Saved { [DataMember] public List<LidRecord> Records { get; set; } = new List<LidRecord>(); }

        public static LidLease Open(ITextStore store) =>
            new LidLease(new PowerSchemes(), Json.Read<Saved>(store.Read(FileName))?.Records, records => Remember(store, records));

        private static bool Remember(ITextStore store, IReadOnlyList<LidRecord> records)
        {
            if (records.Count == 0) { store.Delete(FileName); Schedule(false); return true; }
            if (!store.Write(FileName, Json.Write(new Saved { Records = new List<LidRecord>(records) }))) return false;
            Schedule(true);
            return true;
        }

        /// <summary>되돌릴 기록이 남아 있으면 다음 로그인 복구를 다시 예약한다.</summary>
        public static void Reschedule(ITextStore store)
        {
            if (Json.Read<Saved>(store.Read(FileName))?.Records?.Count > 0) Schedule(true);
        }

        private static void Schedule(bool on)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunOnce))
                    if (on) key.SetValue(Name, LoginItem.Command + " --restore"); else key.DeleteValue(Name, false);
            }
            catch (Exception e) when (e is UnauthorizedAccessException || e is SecurityException || e is IOException) { Log.Write("복구 예약 실패", e); }
        }
    }
}
