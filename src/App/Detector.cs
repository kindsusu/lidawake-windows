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
        private bool detecting, again, checkingDownloads, downloading, readingHeat;

        public Detector(Dispatcher ui, Settings settings, Action<IReadOnlyList<string>> found, Action<bool?> heat)
        {
            this.ui = ui; this.settings = settings; this.found = found; this.heat = heat;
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

        public void Request()
        {
            var wantDownloads = settings.Triggers.Any(t => t.Id == Trigger.DownloadsId && t.Enabled);
            if (wantDownloads && !checkingDownloads)
            {
                checkingDownloads = true;
                Run(DownloadInProgress, false, value =>
                {
                    checkingDownloads = false;
                    var changed = value != downloading;
                    downloading = value;
                    if (changed) Request();
                });
            }
            if (detecting) { again = true; return; }
            detecting = true;
            // 화면 스레드가 바꾸는 목록을 그대로 넘기지 않는다.
            var triggers = settings.Triggers.Select(t => new Trigger { Id = t.Id, Name = t.Name, Enabled = t.Enabled,
                ProcessNames = t.ProcessNames.ToList(), NameContains = t.NameContains.ToList() }).ToList();
            var smart = settings.Smart;
            Run(() => Probe(triggers, smart), null, hits =>
            {
                detecting = false;
                if (again) { again = false; Request(); return; }
                if (hits == null) return;   // 확인하지 못했을 때 '대상 없음'으로 보고 끄지 않는다
                if (downloading && settings.Triggers.Any(t => t.Id == Trigger.DownloadsId && t.Enabled)) hits.Add("다운로드");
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

            var ids = activity.ActiveIds(samples, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, scripts);
            return Detection.Matching(enabled.Where(t => !Detection.SmartIds.Contains(t.Id)), names)
                .Concat(enabled.Where(t => ids.Contains(t.Id))).Select(t => t.Name).ToList();
        }

        private static bool DownloadInProgress()
        {
            var pointer = IntPtr.Zero;
            string? folder;
            try
            {
                if (NativeMethods.SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out pointer) != 0) return false;
                folder = Marshal.PtrToStringUni(pointer);
            }
            finally { Marshal.FreeCoTaskMem(pointer); }
            if (folder == null || !Directory.Exists(folder)) return false;
            var now = DateTime.UtcNow;
            try { return new DirectoryInfo(folder).EnumerateFiles().Any(f => Detection.IsActiveDownload(f.Extension, Modified(f), now)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return false; }
        }

        /// <summary>쓰는 중인 파일은 폴더 목록의 시각이 늦게 바뀌므로 파일에서 직접 다시 읽는다.</summary>
        private static DateTime Modified(FileInfo file) { file.Refresh(); return file.LastWriteTimeUtc; }
    }
}
