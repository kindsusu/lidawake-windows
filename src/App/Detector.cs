using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;
using LidAwake.Core;
using LidAwake.Native;

namespace LidAwake
{
    /// <summary>
    /// 앱·다운로드·발열을 화면 스레드 밖에서 확인하고 결과만 화면 스레드로 돌려준다.
    /// 다운로드 폴더는 네트워크로 옮겨져 있으면 오래 멈출 수 있어 앱 감지와 따로 돈다.
    /// </summary>
    internal sealed class Detector
    {
        private readonly Dispatcher ui;
        private readonly Settings settings;
        private readonly Action<IReadOnlyList<string>> found;
        private readonly Action<bool?> heat;
        private readonly SmartActivity activity = new SmartActivity();
        private readonly HeatReader reader = new HeatReader();
        private readonly Func<bool?> scan;
        private bool detecting, again, scanning, waiting, downloading, readingHeat;
        private double scanStarted, scanned = Seconds;

        /// <param name="found">지금 실행 중인 대상. 확인하지 못했거나 아직 결론이 없으면 부르지 않는다.</param>
        /// <param name="scan">시험에서 다운로드 폴더 확인을 대신한다.</param>
        public Detector(Dispatcher ui, Settings settings, Action<IReadOnlyList<string>> found, Action<bool?> heat, Func<bool?>? scan = null)
        {
            this.ui = ui; this.settings = settings; this.found = found; this.heat = heat; this.scan = scan ?? DownloadInProgress;
        }

        private void Run<T>(Func<T> work, T fallback, Action<T> done) => Task.Run(() =>
        {
            T result;
            try { result = work(); }
            catch (Exception e) { Log.Write("감지 실패", e); result = fallback; }
            ui.BeginInvoke(new Action(() => done(result)));
        });

        public void ReadHeat()
        {
            if (readingHeat) return;
            readingHeat = true;
            Run(reader.Throttled, null, value => { readingHeat = false; heat(value); });
        }

        public void Request() { ScanDownloads(); Ask(); }

        private bool WantDownloads => settings.Triggers.Any(t => t.Id == Trigger.DownloadsId && t.Enabled);
        /// <summary>10분 넘게 폴더를 읽지 못했으면 받는 중으로 보지 않는다. 폴더가 멈춰도 유지가 끝없이 이어지지 않게 한다.</summary>
        private bool Downloading => downloading && WantDownloads && Seconds - scanned < 600;
        private static double Seconds => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        private void ScanDownloads()
        {
            if (!WantDownloads || scanning) return;
            scanning = true;
            scanStarted = Seconds;
            Run(scan, null, value =>
            {
                scanning = false;
                var before = downloading;
                // 잠깐 읽지 못한 것을 '다운로드 끝'으로 보지 않는다.
                if (value != null) { downloading = value.Value; scanned = Seconds; }
                if (waiting || before != downloading) { waiting = false; Ask(); }
            });
        }

        private void Ask()
        {
            if (detecting) { again = true; return; }
            detecting = true;
            // 화면 스레드가 바꾸는 목록을 그대로 넘기지 않는다.
            var triggers = settings.Triggers.Select(t => new Trigger { Id = t.Id, Name = t.Name, Enabled = t.Enabled,
                ProcessNames = t.ProcessNames.ToList(), NameContains = t.NameContains.ToList() }).ToList();
            var smart = settings.Smart;
            Run(() => Probe(triggers, smart), null, hits =>
            {
                detecting = false;
                if (again) { again = false; Ask(); return; }
                if (hits == null) return;   // 확인하지 못했을 때 '대상 없음'으로 보고 끄지 않는다
                if (Downloading) hits.Add("다운로드");
                // '대상 없음'은 다운로드 폴더까지 새로 본 뒤에만 알린다. 폴더가 멈춰 있으면 30초까지만 기다린다.
                if (hits.Count == 0 && WantDownloads && scanning && Seconds - scanStarted < 30) { waiting = true; return; }
                waiting = false;
                found(hits);
            });
        }

        private List<string>? Probe(List<Trigger> triggers, bool smart)
        {
            var enabled = triggers.Where(t => t.Enabled && t.Id != Trigger.DownloadsId).ToList();
            if (enabled.Count == 0) { activity.Reset(); return new List<string>(); }
            var names = ProcessMonitor.Names();
            if (names == null) return null;
            var needSamples = smart || names.Any(ProcessNames.IsRunner);
            var samples = needSamples ? ProcessMonitor.Snapshot() : null;
            var scripts = samples == null ? new Dictionary<int, string>() : ProcessMonitor.Scripts(samples);
            names.UnionWith(scripts.Values);
            if (!smart) { activity.Reset(); return Detection.Matching(enabled, names).Select(t => t.Name).ToList(); }

            var ids = activity.ActiveIds(samples, Seconds, scripts);
            var hits = Detection.Matching(enabled.Where(t => !Detection.SmartIds.Contains(t.Id)), names)
                .Concat(enabled.Where(t => ids.Contains(t.Id))).Select(t => t.Name).ToList();
            // 아직 재지 못한 것을 '활동 없음'으로 알리면, 손으로 끈 직후 다시 켜지거나 작업 중에 꺼진다.
            return hits.Count == 0 && !activity.Conclusive && enabled.Any(t => Detection.SmartIds.Contains(t.Id)) ? null : hits;
        }

        /// <returns>폴더를 읽지 못하면 null</returns>
        private static bool? DownloadInProgress()
        {
            var pointer = IntPtr.Zero;
            string? folder;
            try
            {
                if (NativeMethods.SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out pointer) != 0) return null;
                folder = Marshal.PtrToStringUni(pointer);
            }
            finally { Marshal.FreeCoTaskMem(pointer); }
            if (folder == null || !Directory.Exists(folder)) return null;
            var now = DateTime.UtcNow;
            try { return new DirectoryInfo(folder).EnumerateFiles().Any(f => Detection.IsActiveDownload(f.Extension, Modified(f), now)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        /// <summary>쓰는 중인 파일은 폴더 목록의 시각이 늦게 바뀌므로 파일에서 직접 다시 읽는다.</summary>
        private static DateTime Modified(FileInfo file) { file.Refresh(); return file.LastWriteTimeUtc; }
    }
}
