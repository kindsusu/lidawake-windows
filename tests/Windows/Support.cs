using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Xunit;

// 전원 설정과 레지스트리는 PC에 하나뿐이라 차례대로 돌린다.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace System.Runtime.CompilerServices
{
    /// <summary>.NET Framework에는 없어서 컴파일러가 찾을 이름만 만들어 둔다.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class ModuleInitializerAttribute : Attribute { }
}

namespace LidAwake.WindowsTests
{
    /// <summary>
    /// 앱은 app.manifest 덕분에 처음부터 모니터 배율을 안다. 시험 프로그램은 WPF를 쓰거나 작업 표시줄에 창을 붙이는 순간에야 알게 되므로,
    /// 그냥 두면 어떤 시험이 먼저 도느냐에 따라 픽셀 자리가 달라진다. 첫 시험보다 먼저 앱과 똑같이 맞춘다.
    /// </summary>
    internal static class PixelScale
    {
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDpiAwarenessContext();
        [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);
        private static readonly IntPtr PerMonitorV2 = new IntPtr(-4);

        [ModuleInitializer] internal static void Match() => SetProcessDpiAwarenessContext(PerMonitorV2);

        public static bool SameAsApp => AreDpiAwarenessContextsEqual(GetThreadDpiAwarenessContext(), PerMonitorV2);
    }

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
