using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using LidAwake.Core;
using LidAwake.Native;
using Microsoft.Win32;
using Xunit;

namespace LidAwake.WindowsTests
{
    public class ProcessTests
    {
        private static Process Start(string file, string arguments) =>
            Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;

        [Fact]
        public void 실제_프로세스를_찾고_끝나면_알아챈다()
        {
            using (var child = Start("ping.exe", "-n 60 127.0.0.1"))
            {
                try
                {
                    var job = Assert.Single(ProcessMonitor.Candidates(), j => j.Pid == child.Id);
                    Assert.Equal("ping", job.Name, true);
                    Assert.True(job.Birth > 0); Assert.True(ProcessMonitor.IsRunning(job));
                    Assert.False(ProcessMonitor.IsRunning(new JobIdentity(job.Pid, job.Name, job.Birth - 1)));
                    Assert.Contains("PING", ProcessMonitor.Names()!);
                    var sample = ProcessMonitor.Snapshot()!.Single(s => s.Job.Equals(job));
                    Assert.Equal(Process.GetCurrentProcess().Id, sample.Parent);
                    child.Kill(); child.WaitForExit();
                    Assert.False(ProcessMonitor.IsRunning(job));
                }
                finally { if (!child.HasExited) child.Kill(); }
            }
        }

        [Fact]
        public void 자기_자신은_작업_목록에_없다()
        {
            var own = Process.GetCurrentProcess().Id;
            Assert.DoesNotContain(ProcessMonitor.Candidates(), j => j.Pid == own);
            Assert.False(ProcessMonitor.IsRunning(new JobIdentity(own, "self", 1)));
            Assert.NotNull(ProcessMonitor.WindowedApps());
        }

        [NodeFact]
        public void 노드로_도는_도구를_패키지_폴더로_알아본다()
        {
            using (var folder = new TempFolder())
            {
                var package = Path.Combine(folder.Path, "node_modules", "@openai", "codex", "bin");
                Directory.CreateDirectory(package);
                var script = Path.Combine(package, "index.js");
                File.WriteAllText(script, "setTimeout(() => {}, 60000)");
                using (var child = Start(Tool.Find("node.exe")!, $"\"{script}\""))
                {
                    try { Assert.Equal("codex", ProcessMonitor.Scripts(ProcessMonitor.Snapshot()!)[child.Id]); }
                    finally { child.Kill(); child.WaitForExit(); }
                }
            }
        }

        [Fact]
        public void 감지는_화면_스레드_밖에서_돌고_결과만_돌아온다() => Sta.Run(() =>
        {
            using (var child = Start("ping.exe", "-n 60 127.0.0.1"))
            {
                try
                {
                    var settings = new Settings();
                    settings.Triggers.ForEach(t => t.Enabled = t.Id == Trigger.DownloadsId);
                    settings.Triggers.Add(Trigger.ForApp("ping.exe", "핑"));
                    IReadOnlyList<string>? hits = null; var thread = 0; var heatSeen = false;
                    var detector = new Detector(Dispatcher.CurrentDispatcher, settings, found => { hits = found; thread = Environment.CurrentManagedThreadId; }, _ => heatSeen = true);
                    var clock = Stopwatch.StartNew();
                    for (var i = 0; i < 5; i++) detector.Request();
                    detector.ReadHeat();
                    Assert.True(clock.ElapsedMilliseconds < 500, $"화면 스레드를 {clock.ElapsedMilliseconds}ms 잡음");
                    Assert.True(Sta.Wait(() => hits != null && heatSeen));
                    Assert.Contains("핑", hits!); Assert.Equal(Environment.CurrentManagedThreadId, thread);
                    child.Kill(); child.WaitForExit(); hits = null; detector.Request();
                    Assert.True(Sta.Wait(() => hits != null)); Assert.DoesNotContain("핑", hits!);
                }
                finally { if (!child.HasExited) child.Kill(); }
            }
        });
    }

    public class DetectorTests
    {
        private static Settings OnlyDownloads()
        {
            var settings = new Settings();
            settings.Triggers.ForEach(t => t.Enabled = t.Id == Trigger.DownloadsId);
            return settings;
        }

        [Fact]
        public void 다운로드_폴더를_새로_보기_전에는_대상_없음이라고_하지_않는다() => Sta.Run(() =>
        {
            using (var gate = new System.Threading.ManualResetEventSlim())
            {
                var log = new List<string>();
                var detector = new Detector(Dispatcher.CurrentDispatcher, OnlyDownloads(), hits => log.Add(string.Join(",", hits)), _ => { }, () => { gate.Wait(20000); return true; });
                detector.Request();
                Sta.Wait(() => log.Count > 0, 2); Assert.Empty(log);
                gate.Set();
                Assert.True(Sta.Wait(() => log.Count > 0)); Assert.All(log, hits => Assert.Equal("다운로드", hits));
            }
        });

        [Fact]
        public void 다운로드_폴더를_잠깐_읽지_못해도_끝난_것으로_보지_않는다() => Sta.Run(() =>
        {
            bool? answer = true;
            var scans = 0;
            var log = new List<string>();
            var detector = new Detector(Dispatcher.CurrentDispatcher, OnlyDownloads(), hits => log.Add(string.Join(",", hits)), _ => { },
                () => { System.Threading.Interlocked.Increment(ref scans); return answer; });
            foreach (var (next, expected) in new (bool?, string)[] { (true, "다운로드"), (null, "다운로드"), (false, "") })
            {
                answer = next; log.Clear();
                // 앱처럼 되풀이해 묻는다. 두 번째 확인이 시작됐다면 바뀐 답을 읽은 첫 번째 확인은 처리가 끝난 것이다.
                var until = scans + 2;
                Assert.True(Sta.Wait(() => { detector.Request(); return scans >= until && log.Count > 0 && log.Last() == expected; }), $"{next}: {string.Join("/", log)}");
                if (next == null) Assert.All(log, hits => Assert.Equal("다운로드", hits));
            }
        });
    }

    public class FileTests
    {
        [Fact]
        public void 저장은_바꿔치기로_하고_없으면_null을_준다()
        {
            using (var folder = new TempFolder())
            {
                var store = new FileStore(Path.Combine(folder.Path, "새 폴더"));
                Assert.Null(store.Read("a.json"));
                Assert.True(store.Write("a.json", "하나")); Assert.True(store.Write("a.json", "둘"));
                Assert.Equal("둘", store.Read("a.json"));
                Assert.Equal(new[] { "a.json" }, Directory.GetFiles(Path.Combine(folder.Path, "새 폴더")).Select(Path.GetFileName));
                store.Delete("a.json"); store.Delete("a.json"); Assert.Null(store.Read("a.json"));
                File.WriteAllText(Path.Combine(folder.Path, "막힘"), "");
                Assert.False(new FileStore(Path.Combine(folder.Path, "막힘")).Write("a.json", "셋"));
            }
        }

        [Fact]
        public void 휴대폰_알림_본문은_ntfy_형식이다()
        {
            var body = Alerts.Body("example-topic", "제목", "내용 \"따옴표\"", 5);
            Assert.Contains("\"topic\":\"example-topic\"", body); Assert.Contains("\"title\":\"제목\"", body);
            Assert.Contains("\"priority\":5", body); Assert.Contains("\\\"따옴표\\\"", body);
            var topic = Alerts.RandomTopic(); Assert.True(NtfyTopic.Valid(topic)); Assert.NotEqual(topic, Alerts.RandomTopic());
        }
    }

    public sealed class LoginItemTests : IDisposable
    {
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run", Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private readonly object? saved;

        public LoginItemTests() { using (var key = Registry.CurrentUser.OpenSubKey(Run)) saved = key?.GetValue("LidAwake"); }
        public void Dispose() { LoginItem.Set(false); if (saved != null) using (var key = Registry.CurrentUser.CreateSubKey(Run)) key.SetValue("LidAwake", saved); }

        [Fact]
        public void 로그인_시_자동_실행을_켜고_끄고_작업_관리자의_끔을_따른다()
        {
            Assert.True(LoginItem.Set(true)); Assert.True(LoginItem.Enabled);
            using (var key = Registry.CurrentUser.OpenSubKey(Run)) Assert.Equal(LoginItem.Command, key!.GetValue("LidAwake"));
            using (var key = Registry.CurrentUser.CreateSubKey(Approved)) key.SetValue("LidAwake", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            Assert.False(LoginItem.Enabled);
            LoginItem.Refresh(); Assert.False(LoginItem.Enabled);
            Assert.True(LoginItem.Set(true)); Assert.True(LoginItem.Enabled);
            using (var key = Registry.CurrentUser.CreateSubKey(Run)) key.SetValue("LidAwake", "\"C:\\옛 위치\\LidAwake.exe\"");
            LoginItem.Refresh();
            using (var key = Registry.CurrentUser.OpenSubKey(Run)) Assert.Equal(LoginItem.Command, key!.GetValue("LidAwake"));
            Assert.True(LoginItem.Set(false)); Assert.False(LoginItem.Enabled);
        }
    }

    public class MessageTests
    {
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        [Fact]
        public void 덮개와_로그아웃과_종료_알림을_받는다() => Sta.Run(() =>
        {
            using (var window = new MessageWindow())
            {
                var log = new List<string>();
                window.Lid += closed => log.Add(closed ? "닫힘" : "열림");
                window.Resumed += () => log.Add("깨어남"); window.SessionEnding += () => log.Add("로그아웃");
                window.CloseRequested += () => log.Add("닫기"); window.HotKey += log.Add;
                Sta.Wait(() => false, 1); log.Clear();

                var data = Marshal.AllocHGlobal(24);
                try
                {
                    Marshal.Copy(new Guid("BA3E0F4D-B817-4094-A2D1-D56379E6A0F3").ToByteArray(), 0, data, 16);
                    Marshal.WriteInt32(data, 16, 4);
                    foreach (var state in new[] { 0, 1 }) { Marshal.WriteInt32(data, 20, state); SendMessage(window.Handle, 0x218, new IntPtr(0x8013), data); }
                }
                finally { Marshal.FreeHGlobal(data); }
                SendMessage(window.Handle, 0x218, new IntPtr(0x12), IntPtr.Zero);
                Assert.Equal(new IntPtr(1), SendMessage(window.Handle, 0x11, IntPtr.Zero, IntPtr.Zero));
                SendMessage(window.Handle, 0x16, IntPtr.Zero, IntPtr.Zero);
                SendMessage(window.Handle, 0x16, new IntPtr(1), IntPtr.Zero);
                SendMessage(window.Handle, 0x312, new IntPtr(1), IntPtr.Zero); SendMessage(window.Handle, 0x312, new IntPtr(2), IntPtr.Zero);
                SendMessage(window.Handle, 0x10, IntPtr.Zero, IntPtr.Zero);
                Assert.Equal(new[] { "닫힘", "열림", "깨어남", "로그아웃", "power", "extend:30", "닫기" }, log);
            }
        });
    }
}
