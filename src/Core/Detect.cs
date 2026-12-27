using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace LidAwake.Core
{
    /// <summary>자동 켜기 대상</summary>
    [DataContract]
    public sealed class Trigger
    {
        public const string DownloadsId = "downloads";

        [DataMember] public string Id { get; set; } = "";
        [DataMember] public string Name { get; set; } = "";
        /// <summary>실행 파일 이름(.exe 제외, 명령줄 도구 포함)</summary>
        [DataMember] public List<string> ProcessNames { get; set; } = new List<string>();
        /// <summary>프로세스 이름에 이 낱말이 들어가면 일치. 실행 파일 이름을 모르는 앱용</summary>
        [DataMember] public List<string> NameContains { get; set; } = new List<string>();
        [DataMember] public bool Enabled { get; set; } = true;
        [DataMember] public bool BuiltIn { get; set; }

        [OnDeserialized]
        private void Repair(StreamingContext _)
        {
            Id = Id ?? ""; Name = Name ?? "";
            ProcessNames = ProcessNames ?? new List<string>();
            NameContains = NameContains ?? new List<string>();
        }

        public static List<Trigger> Defaults() => new List<Trigger>
        {
            new Trigger { Id = "claude", Name = "Claude", ProcessNames = { "claude" }, BuiltIn = true },
            new Trigger { Id = "codex", Name = "Codex (ChatGPT)", ProcessNames = { "codex", "chatgpt" }, BuiltIn = true },
            new Trigger { Id = "gemini", Name = "Gemini", ProcessNames = { "gemini" }, NameContains = { "gemini" }, BuiltIn = true },
            new Trigger { Id = DownloadsId, Name = "다운로드 진행 중", BuiltIn = true }
        };

        /// <summary>새 버전에서 기본 대상이 늘면 뒤에 붙인다.</summary>
        public static List<Trigger> Merge(IEnumerable<Trigger>? saved)
        {
            var list = (saved ?? Enumerable.Empty<Trigger>()).Where(t => t != null && t.Id != "").ToList();
            foreach (var item in Defaults()) if (list.All(t => t.Id != item.Id)) list.Add(item);
            return list;
        }

        public static Trigger ForApp(string executable, string? title)
        {
            var process = Core.ProcessNames.Display(executable);
            return new Trigger { Id = "app:" + process.ToLowerInvariant(), Name = string.IsNullOrWhiteSpace(title) ? process : title!.Trim(), ProcessNames = { process } };
        }
    }

    public static class Detection
    {
        public static readonly string[] SmartIds = { "claude", "codex", "gemini" };

        /// <summary>실행 중인 이름과 맞는 대상. 다운로드는 폴더를 읽어야 해서 따로 확인한다.</summary>
        public static List<Trigger> Matching(IEnumerable<Trigger> triggers, ISet<string> names) => triggers
            .Where(t => t.Enabled && t.Id != Trigger.DownloadsId)
            .Where(t => t.ProcessNames.Any(names.Contains)
                || t.NameContains.Any(w => w.Length > 0 && names.Any(n => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)))
            .ToList();

        private static readonly HashSet<string> Partial = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".crdownload", ".download", ".part", ".partial", ".opdownload" };

        /// <summary>받는 중 파일이면서 최근 10분 안에 바뀌었는가. 버려진 조각 파일은 뺀다.</summary>
        public static bool IsActiveDownload(string extension, DateTime modifiedUtc, DateTime nowUtc) =>
            Partial.Contains(extension) && modifiedUtc > nowUtc.AddMinutes(-10);
    }
}
