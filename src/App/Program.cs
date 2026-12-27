using System;
using System.Linq;
using System.Threading;
using System.Windows;

namespace LidAwake
{
    internal static class Program
    {
        private const string InstanceName = @"Local\LidAwake.Instance", RevealName = @"Local\LidAwake.Reveal";

        [STAThread]
        private static int Main(string[] args)
        {
            var restoring = args.Contains("--restore");
            // 이미 실행 중이면 그쪽 화면을 열고 끝낸다. 두 개가 같은 덮개 설정을 다투지 않게 한다.
            if (!restoring && EventWaitHandle.TryOpenExisting(RevealName, out var running)) { using (running) running.Set(); return 0; }
            using (var instance = new Mutex(false, InstanceName))
            {
                if (!Enter(instance, restoring ? TimeSpan.Zero : TimeSpan.FromSeconds(10)))
                {
                    // 로그인 복구 예약은 한 번 실행되면 사라진다. 앱이 이미 유지 중이면 다음 로그인을 위해 다시 걸어 둔다.
                    if (restoring) LeaseFile.Reschedule(new FileStore(AppFolder.Path));
                    return 0;
                }
                try { return restoring ? Restore() : RunApp(); }
                finally { instance.ReleaseMutex(); }
            }
        }

        private static bool Enter(Mutex instance, TimeSpan wait)
        {
            try { return instance.WaitOne(wait); }
            catch (AbandonedMutexException) { return true; }    // 지난 실행이 갑자기 죽었다
        }

        /// <summary>화면 없이 남은 덮개 설정만 되돌린다. 갑자기 재부팅된 뒤 로그인할 때 한 번 불린다.</summary>
        private static int Restore()
        {
            var store = new FileStore(AppFolder.Path);
            var lease = LeaseFile.Open(store);
            if (!lease.Owned) return 0;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (lease.Reconcile(Core.LidWant.None, true)) return 0;
                Thread.Sleep(1000);
            }
            Log.Write("덮개 설정 복구 실패");
            LeaseFile.Reschedule(store);
            return 1;
        }

        private static int RunApp()
        {
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (_, e) => { Log.Write("처리하지 못한 오류", e.Exception); e.Handled = true; };
                // 앱이 곧 죽는다. 엔진 상태를 믿지 말고 디스크에 남긴 원래 값으로 되돌린다.
                AppDomain.CurrentDomain.UnhandledException += (_, e) => { Log.Write("앱이 멈춤", e.ExceptionObject as Exception); Restore(); };
                using (var reveal = new EventWaitHandle(false, EventResetMode.AutoReset, RevealName))
                using (var tray = new TrayApp())
                {
                    var waiting = ThreadPool.RegisterWaitForSingleObject(reveal, (_, __) => tray.Reveal(), null, Timeout.Infinite, false);
                    tray.Start();
                    app.Run();
                    waiting.Unregister(null);
                }
                return 0;
            }
            catch (Exception e)
            {
                Log.Write("앱을 열지 못함", e);
                Restore();
                MessageBox.Show("깨어있기를 열지 못했습니다. 덮개를 닫으면 평소처럼 잠드는지 확인해 주세요.\n\n오류 기록: " + AppFolder.Path + "\\error.log", "깨어있기");
                return 1;
            }
        }
    }
}
