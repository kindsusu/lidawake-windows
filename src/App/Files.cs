using System;
using System.IO;
using System.Text;
using LidAwake.Core;

namespace LidAwake
{
    internal static class AppFolder
    {
        /// <summary>설정·기록을 두는 곳. 시험할 때만 환경 변수로 바꾼다.</summary>
        public static string Path
        {
            get
            {
                var custom = Environment.GetEnvironmentVariable("LIDAWAKE_DATA");
                return !string.IsNullOrWhiteSpace(custom) ? custom!
                    : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LidAwake");
            }
        }
    }

    /// <summary>쓰는 도중 전원이 나가도 이전 내용이 남도록 임시 파일에 쓴 뒤 바꿔치기한다.</summary>
    internal sealed class FileStore : ITextStore
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private readonly string folder;
        public FileStore(string folder) { this.folder = folder; }

        public string? Read(string name)
        {
            try { return File.ReadAllText(Path.Combine(folder, name), Utf8); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        public bool Write(string name, string text)
        {
            var target = Path.Combine(folder, name);
            var temporary = target + ".tmp";
            try
            {
                Directory.CreateDirectory(folder);
                using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    var bytes = Utf8.GetBytes(text);
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (File.Exists(target)) File.Replace(temporary, target, null); else File.Move(temporary, target);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Log.Write("저장 실패: " + name, e); return false; }
        }

        public void Delete(string name)
        {
            try { File.Delete(Path.Combine(folder, name)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Log.Write("삭제 실패: " + name, e); }
        }
    }

    /// <summary>오류만 남긴다. 작업 이름·명령·알림 주제는 적지 않는다.</summary>
    internal static class Log
    {
        private static readonly object Gate = new object();

        public static void Write(string what, Exception? error = null)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(AppFolder.Path);
                    var file = Path.Combine(AppFolder.Path, "error.log");
                    if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024) File.Delete(file);
                    File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {what}{(error == null ? "" : Environment.NewLine + error)}{Environment.NewLine}");
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
        }
    }
}
