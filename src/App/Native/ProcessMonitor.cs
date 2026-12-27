using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using LidAwake.Core;
using static LidAwake.Native.NativeMethods;

namespace LidAwake.Native
{
    /// <summary>현재 로그인 세션의 프로세스만 본다. 창 제목, 파일 경로, 환경 변수는 읽지 않는다.</summary>
    internal static class ProcessMonitor
    {
        private struct Entry { public int Pid, Parent; public string Name; }

        private static readonly int OwnPid = Process.GetCurrentProcess().Id;
        private static readonly uint OwnSession = ProcessIdToSessionId((uint)OwnPid, out var session) ? session : 0;

        private static List<Entry>? List()
        {
            var snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot == InvalidHandle || snapshot == IntPtr.Zero) return null;
            try
            {
                var result = new List<Entry>();
                var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                for (var more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
                {
                    if (entry.Pid <= 4 || !ProcessIdToSessionId(entry.Pid, out var session) || session != OwnSession) continue;
                    result.Add(new Entry { Pid = (int)entry.Pid, Parent = (int)entry.ParentPid, Name = ProcessNames.Display(entry.Name) });
                }
                return result.Count == 0 ? null : result;
            }
            finally { CloseHandle(snapshot); }
        }

        /// <summary>실행 중인 이름. 관리자 권한으로 도는 프로세스도 이름은 볼 수 있다.</summary>
        public static HashSet<string>? Names()
        {
            var list = List();
            return list == null ? null : new HashSet<string>(list.Where(e => e.Pid != OwnPid).Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        }

        public static List<WorkSample>? Snapshot()
        {
            var list = List();
            if (list == null) return null;
            var samples = new List<WorkSample>(list.Count);
            foreach (var entry in list)
            {
                if (entry.Pid == OwnPid) continue;
                var process = OpenProcess(QueryLimited, false, (uint)entry.Pid);
                if (process == IntPtr.Zero) continue;
                try
                {
                    if (!Alive(process) || !GetProcessTimes(process, out var created, out _, out var kernel, out var user)) continue;
                    samples.Add(new WorkSample(new JobIdentity(entry.Pid, entry.Name, created), entry.Parent, kernel + user));
                }
                finally { CloseHandle(process); }
            }
            return samples.Count == 0 ? null : samples;
        }

        private static bool Alive(IntPtr process) => !GetExitCodeProcess(process, out var code) || code == StillActive;

        public static bool IsRunning(JobIdentity job)
        {
            if (job.Pid <= 4 || job.Pid == OwnPid || job.Birth <= 0) return false;
            var process = OpenProcess(QueryLimited, false, (uint)job.Pid);
            if (process == IntPtr.Zero)
            {
                if (Marshal.GetLastWin32Error() == InvalidParameter) return false;
                // 잠깐 읽지 못한 것 때문에 작업 중에 잠들면 안 된다. 목록에도 없을 때만 끝난 것으로 본다.
                var list = List();
                return list == null || list.Any(e => e.Pid == job.Pid);
            }
            try
            {
                if (!Alive(process)) return false;
                return !GetProcessTimes(process, out var created, out _, out _, out _) || created == job.Birth;
            }
            finally { CloseHandle(process); }
        }

        public static List<JobIdentity> Candidates() => ProcessNames.Candidates(Snapshot() ?? new List<WorkSample>());

        /// <summary>창이 떠 있는 프로그램 이름. 스토어 앱처럼 실행 파일을 찾기 어려운 앱을 자동 켜기에 넣을 때 쓴다.</summary>
        public static List<string> WindowedApps()
        {
            var pids = new HashSet<int>();
            EnumWindows((window, _) =>
            {
                if (IsWindowVisible(window) && GetWindowTextLength(window) > 0) { GetWindowThreadProcessId(window, out var pid); pids.Add((int)pid); }
                return true;
            }, IntPtr.Zero);
            var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "explorer", "applicationframehost", "textinputhost", "systemsettings", "shellexperiencehost" };
            return (List() ?? new List<Entry>()).Where(e => e.Pid != OwnPid && pids.Contains(e.Pid) && !hidden.Contains(e.Name))
                .Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static readonly Dictionary<JobIdentity, string?> scripts = new Dictionary<JobIdentity, string?>();

        /// <summary>
        /// node·bun·deno로 도는 도구의 이름. 처음 보는 프로세스가 있을 때만 명령줄을 묻고 이름만 남긴다.
        /// 감지 스레드 하나에서만 부른다.
        /// </summary>
        public static Dictionary<int, string> Scripts(IReadOnlyList<WorkSample> samples)
        {
            var runners = samples.Select(s => s.Job).Where(j => ProcessNames.IsRunner(j.Name)).ToList();
            foreach (var gone in scripts.Keys.Where(k => !runners.Contains(k)).ToList()) scripts.Remove(gone);
            if (runners.Any(j => !scripts.ContainsKey(j)))
            {
                var lines = new Dictionary<int, string?>();
                try
                {
                    using (var search = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name='node.exe' OR Name='bun.exe' OR Name='deno.exe'"))
                    using (var found = search.Get())
                        foreach (var item in found) using (item) lines[Convert.ToInt32(item["ProcessId"])] = item["CommandLine"] as string;
                }
                catch (Exception e) when (e is ManagementException || e is COMException || e is UnauthorizedAccessException) { }
                foreach (var job in runners.Where(j => !scripts.ContainsKey(j)))
                    scripts[job] = lines.TryGetValue(job.Pid, out var line) ? ProcessNames.Script(line) : null;
            }
            return runners.Where(j => scripts[j] != null).ToDictionary(j => j.Pid, j => scripts[j]!);
        }
    }
}
