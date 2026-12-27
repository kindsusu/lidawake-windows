using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace LidAwake.Core
{
    /// <summary>
    /// 프로세스 번호는 재사용되므로 시작 시각(100ns 단위)을 함께 비교한다. 이름은 표시용이라 비교하지 않는다.
    /// </summary>
    public sealed class JobIdentity : IEquatable<JobIdentity>
    {
        public JobIdentity(int pid, string name, long birth) { Pid = pid; Name = name; Birth = birth; }
        public int Pid { get; }
        public string Name { get; }
        public long Birth { get; }

        public bool Equals(JobIdentity? other) => other != null && Pid == other.Pid && Birth == other.Birth;
        public override bool Equals(object? obj) => Equals(obj as JobIdentity);
        public override int GetHashCode() => unchecked(Pid * 397 ^ Birth.GetHashCode());
    }

    public sealed class WorkSample
    {
        public WorkSample(JobIdentity job, int parent, long cpuTicks) { Job = job; Parent = parent; CpuTicks = cpuTicks; }
        public JobIdentity Job { get; }
        public int Parent { get; }
        /// <summary>사용한 CPU 시간(100ns 단위)</summary>
        public long CpuTicks { get; }
    }

    public static class ProcessNames
    {
        /// <summary>경로와 .exe, 화면에 보이지 않는 문자를 뺀 표시 이름</summary>
        public static string Display(string value)
        {
            var last = value.Replace('/', '\\').TrimEnd('\\');
            last = last.Substring(last.LastIndexOf('\\') + 1);
            var clean = new StringBuilder();
            foreach (var c in last)
            {
                var category = CharUnicodeInfo.GetUnicodeCategory(c);
                if (category != UnicodeCategory.Control && category != UnicodeCategory.Format) clean.Append(c);
            }
            var name = clean.ToString().Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            if (name.Length == 0) return "작업";
            return name.Length > 64 ? name.Substring(0, 64) : name;
        }

        private static readonly HashSet<string> Tools = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msbuild", "devenv", "dotnet", "cl", "link", "clang", "gcc", "cmake", "ninja", "make", "cargo", "rustc",
            "node", "bun", "deno", "npm", "pnpm", "yarn", "java", "javac", "gradle", "python", "pythonw", "py", "ruby", "go",
            "ffmpeg", "codex", "claude", "gemini", "curl", "wget", "robocopy", "rclone", "docker", "wsl", "git", "pytest",
            "powershell", "pwsh", "cmd", "bash", "7z", "handbrakecli"
        };

        private static readonly HashSet<string> Services = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "sihost", "taskhostw", "ctfmon", "runtimebroker", "searchhost", "searchapp", "startmenuexperiencehost",
            "shellexperiencehost", "shellhost", "textinputhost", "applicationframehost", "systemsettings", "dllhost", "conhost",
            "openconsole", "svchost", "backgroundtaskhost", "smartscreen", "securityhealthsystray", "widgets", "widgetservice",
            "lockapp", "useroobebroker", "crashpad_handler", "msedgewebview2", "fontdrvhost", "dwm", "winlogon", "csrss",
            "crossdeviceservice", "phoneexperiencehost", "audiodg", "rundll32", "unsecapp", "wmiprvse"
        };

        public static List<JobIdentity> Candidates(IEnumerable<WorkSample> samples) => samples.Select(s => s.Job)
            .Where(j => !Services.Contains(j.Name))
            .OrderBy(j => Tools.Contains(j.Name) ? 0 : 1)
            .ThenBy(j => j.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(j => j.Pid)
            .ToList();

        public static bool IsRunner(string name) => name.Equals("node", StringComparison.OrdinalIgnoreCase)
            || name.Equals("bun", StringComparison.OrdinalIgnoreCase) || name.Equals("deno", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// node·bun·deno로 도는 명령줄 도구의 이름. npm이 설치한 도구는 실행 파일이 index.js처럼 뜻 없는 이름일 수 있어
        /// 패키지 폴더로 알아본다. 명령줄은 이 판단에만 쓰고 저장하거나 표시하지 않는다.
        /// </summary>
        public static string? Script(string? commandLine)
        {
            var args = Split(commandLine ?? "");
            for (var i = 1; i < args.Count; i++)
            {
                if (args[i].StartsWith("-", StringComparison.Ordinal)) continue;
                var path = args[i].Replace('\\', '/').ToLowerInvariant();
                if (path == "run" || path == "x") continue;
                if (path.Contains("/@anthropic-ai/claude-code/")) return "claude";
                if (path.Contains("/@openai/codex/")) return "codex";
                if (path.Contains("/@google/gemini-cli/")) return "gemini";
                var file = path.Substring(path.LastIndexOf('/') + 1);
                foreach (var ext in new[] { ".js", ".mjs", ".cjs", ".ts" })
                    if (file.EndsWith(ext, StringComparison.Ordinal)) file = file.Substring(0, file.Length - ext.Length);
                return file.Length == 0 ? null : file;
            }
            return null;
        }

        private static List<string> Split(string line)
        {
            var result = new List<string>();
            var part = new StringBuilder();
            bool quoted = false, any = false;
            foreach (var c in line)
            {
                if (c == '"') { quoted = !quoted; any = true; }
                else if (char.IsWhiteSpace(c) && !quoted) { if (any) { result.Add(part.ToString()); part.Clear(); any = false; } }
                else { part.Append(c); any = true; }
            }
            if (any) result.Add(part.ToString());
            return result;
        }
    }

    /// <summary>
    /// 열려 있기만 한 AI 앱과 일하는 중인 앱을 구분하는 표준 값은 없다. 앱과 그 아래 프로세스의 CPU 증가량으로 추정한다.
    /// 감지 스레드 하나에서만 사용한다.
    /// </summary>
    public sealed class SmartActivity
    {
        private static readonly Dictionary<string, string> Assistants = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["claude"] = "claude", ["claude-code"] = "claude", ["claude code"] = "claude",
            ["codex"] = "codex", ["codex-x86_64-pc-windows-msvc"] = "codex", ["codex-aarch64-pc-windows-msvc"] = "codex",
            ["chatgpt"] = "codex", ["gemini"] = "gemini", ["gemini-cli"] = "gemini"
        };
        private const double Grace = 180;
        private Dictionary<JobIdentity, long> previous = new Dictionary<JobIdentity, long>();
        private double? lastCheck;
        private HashSet<string> pending = new HashSet<string>();
        private readonly Dictionary<string, double> deadlines = new Dictionary<string, double>();

        /// <summary>마지막 확인을 믿을 수 있는가. 첫 측정이거나 약한 활동을 한 번 더 봐야 하면 false이고, 그때의 '활동 없음'은 결론이 아니다.</summary>
        public bool Conclusive { get; private set; }

        public void Reset() { previous.Clear(); lastCheck = null; pending.Clear(); deadlines.Clear(); Conclusive = false; }

        /// <param name="scripts">node 등으로 도는 도구의 프로세스 번호와 이름</param>
        /// <param name="now">단조 증가하는 초</param>
        public HashSet<string> ActiveIds(IReadOnlyList<WorkSample>? samples, double now, IReadOnlyDictionary<int, string>? scripts = null)
        {
            foreach (var id in deadlines.Where(d => d.Value <= now).Select(d => d.Key).ToList()) deadlines.Remove(id);
            if (samples == null) { Conclusive = false; return new HashSet<string>(deadlines.Keys); }
            var elapsed = now - (lastCheck ?? now);
            if (lastCheck != null && elapsed < 1) return new HashSet<string>(deadlines.Keys);

            var parents = new Dictionary<int, int>();
            var owners = new Dictionary<int, string>();
            var births = new Dictionary<int, long>();
            var cpu = new Dictionary<JobIdentity, long>();
            foreach (var sample in samples)
            {
                var job = sample.Job;
                parents[job.Pid] = sample.Parent;
                births[job.Pid] = job.Birth;
                if (Assistants.TryGetValue(job.Name, out var id)
                    || scripts != null && scripts.TryGetValue(job.Pid, out var script) && Assistants.TryGetValue(script, out id))
                    owners[job.Pid] = id;
                cpu[job] = sample.CpuTicks;
            }
            var before = previous;
            previous = cpu;
            lastCheck = now;

            // 첫 측정, 긴 공백 뒤, 번호가 재사용된 프로세스의 누적값은 새 활동으로 보지 않는다.
            if (elapsed <= 0 || elapsed > Grace) { pending.Clear(); Conclusive = false; return new HashSet<string>(deadlines.Keys); }
            var usage = new Dictionary<string, double>();
            foreach (var sample in samples)
            {
                if (!before.TryGetValue(sample.Job, out var old) || sample.CpuTicks <= old) continue;
                var pid = sample.Job.Pid;
                for (var depth = 0; depth < 32; depth++)
                {
                    if (owners.TryGetValue(pid, out var id))
                    {
                        usage.TryGetValue(id, out var sum);
                        usage[id] = sum + (sample.CpuTicks - old) / (double)TimeSpan.TicksPerSecond / elapsed;
                        break;
                    }
                    // Windows는 부모가 끝나도 부모 번호를 그대로 둔다. 부모가 자식보다 나중에 시작했다면 번호가 재사용된 것이다.
                    if (!parents.TryGetValue(pid, out var parent) || parent <= 4 || parent == pid
                        || !births.TryGetValue(parent, out var born) || born > births[pid]) break;
                    pid = parent;
                }
            }
            // 코어의 8%가 한 번, 또는 3%가 연속 두 번이면 활동으로 본다. 화면 갱신 정도의 흔들림은 뺀다.
            var next = new HashSet<string>();
            foreach (var pair in usage.Where(u => u.Value >= 0.03))
            {
                if (pair.Value >= 0.08 || pending.Contains(pair.Key)) deadlines[pair.Key] = now + Grace;
                next.Add(pair.Key);
            }
            pending = next;
            Conclusive = deadlines.Count > 0 || pending.Count == 0;
            return new HashSet<string>(deadlines.Keys);
        }
    }
}
