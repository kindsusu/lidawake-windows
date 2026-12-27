using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;
using Xunit;

// 전원 설정과 레지스트리는 PC에 하나뿐이라 차례대로 돌린다.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace LidAwake.WindowsTests
{
    internal static class Sta
    {
        /// <summary>WPF와 클립보드는 STA 스레드에서만 쓸 수 있다.</summary>
        public static void Run(Action action)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { action(); } catch (Exception e) { failure = e; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        /// <summary>조건이 맞을 때까지 창 메시지를 처리하며 기다린다.</summary>
        public static bool Wait(Func<bool> done, int seconds = 20)
        {
            var clock = Stopwatch.StartNew();
            while (!done())
            {
                if (clock.Elapsed.TotalSeconds > seconds) return false;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(20);
            }
            return true;
        }
    }

    internal static class Tool
    {
        public static string Run(string file, string arguments)
        {
            using (var process = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!)
            {
                var text = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                return text;
            }
        }

        /// <summary>앱 코드와 다른 길(powercfg)로 읽은 덮개 동작 값. [충전기, 배터리]</summary>
        public static uint[] LidIndexes(Guid scheme) => Run("powercfg.exe", $"/qh {scheme} SUB_BUTTONS LIDACTION")
            .Split('\n').Where(l => l.Contains("0x")).Reverse().Take(2).Reverse()   // 화면 언어와 상관없이 마지막 두 줄이 지금 값이다
            .Select(l => Convert.ToUInt32(l.Substring(l.LastIndexOf("0x", StringComparison.Ordinal) + 2).Trim(), 16)).ToArray();

        public static string? Find(string file) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
            .Where(p => p.Trim().Length > 0).Select(p => Path.Combine(p.Trim(), file)).FirstOrDefault(File.Exists);
    }

    internal sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LidAwake-test-" + Guid.NewGuid().ToString("N"));
        public TempFolder() { Directory.CreateDirectory(Path); }
        public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    internal sealed class NodeFactAttribute : FactAttribute
    {
        public NodeFactAttribute() { if (Tool.Find("node.exe") == null) Skip = "node.exe가 없는 PC"; }
    }
}
