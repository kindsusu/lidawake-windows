using System;
using System.Collections.Generic;
using System.Linq;
using LidAwake.Core;
using Xunit;

namespace LidAwake.CoreTests
{
    public class WorkTests
    {
        private static WorkSample Sample(int pid, string name, long milliseconds, int parent = 1, long birth = 1) =>
            new WorkSample(new JobIdentity(pid, name, birth), parent, milliseconds * TimeSpan.TicksPerMillisecond);

        private static readonly string[] None = new string[0];

        [Fact]
        public void 작업은_번호와_시작_시각이_모두_같아야_같은_작업()
        {
            var job = new JobIdentity(99, "swift", 123456);
            Assert.NotEqual(job, new JobIdentity(99, "swift", 123457));
            Assert.NotEqual(job, new JobIdentity(98, "swift", 123456));
            Assert.Equal(job, new JobIdentity(99, "clang", 123456));
            Assert.Single(new HashSet<JobIdentity> { job, new JobIdentity(99, "clang", 123456) });
        }

        [Theory]
        [InlineData(@"C:\Tools\node.exe", "node")]
        [InlineData("C:/Tools/\u202Epython.EXE\n", "python")]
        [InlineData("ffmpeg", "ffmpeg")]
        [InlineData("\u200B", "작업")]
        [InlineData("", "작업")]
        public void 표시_이름에서_경로와_숨은_글자를_뺀다(string value, string expected) => Assert.Equal(expected, ProcessNames.Display(value));

        [Fact]
        public void 작업_목록은_도구를_먼저_보이고_시스템_항목은_뺀다()
        {
            var list = ProcessNames.Candidates(new[] { Sample(10, "notepad", 0), Sample(11, "explorer", 0), Sample(12, "python", 0), Sample(13, "claude", 0), Sample(14, "conhost", 0) });
            Assert.Equal(new[] { "claude", "python", "notepad" }, list.Select(j => j.Name));
        }

        [Theory]
        [InlineData("\"C:\\Program Files\\nodejs\\node.exe\" \"C:\\Users\\me\\AppData\\Roaming\\npm\\node_modules\\@anthropic-ai\\claude-code\\cli.js\" --resume", "claude")]
        [InlineData("node C:\\npm\\node_modules\\@openai\\codex\\bin\\codex.js", "codex")]
        [InlineData("node --no-warnings C:\\npm\\node_modules\\@google\\gemini-cli\\dist\\index.js", "gemini")]
        [InlineData("bun run build.ts", "build")]
        [InlineData("node server.js", "server")]
        [InlineData("node", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void 노드로_도는_명령줄_도구를_알아본다(string? line, string? expected) => Assert.Equal(expected, ProcessNames.Script(line));

        [Fact]
        public void 번호가_재사용된_프로세스의_누적값은_새_활동이_아니다()
        {
            var activity = new SmartActivity();
            var idle = Sample(1002, "Codex", 10_000);
            Assert.Empty(activity.ActiveIds(new[] { idle }, 0));
            Assert.Empty(activity.ActiveIds(new[] { idle, Sample(1003, "other", 2000) }, 15));
            var replacement = Sample(1002, "Codex", 200_000, birth: 2);
            Assert.Empty(activity.ActiveIds(new[] { replacement }, 30));
            var helper = Sample(1004, "Helper", 300, 1002, 3);
            Assert.Empty(activity.ActiveIds(new[] { replacement, helper, Sample(1005, "swift", 510, 1004, 4) }, 45));
            var busy = new[] { replacement, helper, Sample(1005, "swift", 2010, 1004, 4) };
            Assert.Equal(new[] { "codex" }, activity.ActiveIds(busy, 60));
            Assert.Equal(new[] { "codex" }, activity.ActiveIds(busy, 165));
            Assert.Equal(new[] { "codex" }, activity.ActiveIds(null, 225));
            Assert.Equal(None, activity.ActiveIds(busy, 240));
        }

        [Fact]
        public void 부모보다_먼저_시작한_프로세스는_그_부모의_자식이_아니다()
        {
            var activity = new SmartActivity();
            WorkSample[] At(long cpu) => new[] { Sample(1002, "claude", 0, birth: 50), Sample(1005, "miner", cpu, 1002, 10) };
            activity.ActiveIds(At(0), 0);
            Assert.Empty(activity.ActiveIds(At(9000), 15));
        }

        [Fact]
        public void 약한_활동은_두_번_이어져야_하고_긴_공백은_무시한다()
        {
            var activity = new SmartActivity();
            Assert.False(activity.Conclusive);
            WorkSample[] At(long assistant, long other) => new[] { Sample(1002, "Claude", assistant), Sample(1008, "Gemini", assistant), Sample(1007, "Codexception", other) };
            Assert.Empty(activity.ActiveIds(At(0, 0), 0)); Assert.False(activity.Conclusive);
            Assert.Empty(activity.ActiveIds(At(500, 3000), 15)); Assert.False(activity.Conclusive);
            Assert.Equal(new[] { "claude", "gemini" }, activity.ActiveIds(At(1000, 6000), 30).OrderBy(i => i)); Assert.True(activity.Conclusive);
            activity.Reset();
            Assert.Empty(activity.ActiveIds(At(1000, 6000), 45));
            Assert.Empty(activity.ActiveIds(new[] { Sample(1002, "Claude", 100_000) }, 500)); Assert.False(activity.Conclusive);
            Assert.Empty(activity.ActiveIds(new[] { Sample(1002, "Claude", 100_005) }, 515)); Assert.True(activity.Conclusive);
        }

        [Fact]
        public void 노드로_도는_도구의_활동은_스크립트_이름으로_센다()
        {
            var activity = new SmartActivity();
            var scripts = new Dictionary<int, string> { [1002] = "gemini" };
            activity.ActiveIds(new[] { Sample(1002, "node", 0), Sample(1003, "node", 0) }, 0, scripts);
            Assert.Equal(new[] { "gemini" }, activity.ActiveIds(new[] { Sample(1002, "node", 3000), Sample(1003, "node", 9000) }, 15, scripts));
        }

        [Fact]
        public void 켜기_대상은_이름이_정확히_맞아야_한다()
        {
            var triggers = Trigger.Defaults();
            HashSet<string> Names(params string[] names) => new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            string[] Match(params string[] names) => Detection.Matching(triggers, Names(names)).Select(t => t.Id).ToArray();
            Assert.Equal(new[] { "claude" }, Match("Claude", "explorer"));
            Assert.Equal(new[] { "codex" }, Match("ChatGPT"));
            Assert.Equal(new[] { "gemini" }, Match("Google Gemini"));
            Assert.Empty(Match("claudette", "codexception", "downloads"));
            triggers[0].Enabled = false;
            Assert.Empty(Match("claude"));
        }

        [Fact]
        public void 받는_중_파일은_최근_10분_안에_바뀐_것만()
        {
            var now = new DateTime(2026, 6, 15, 3, 0, 0, DateTimeKind.Utc);
            Assert.True(Detection.IsActiveDownload(".crdownload", now.AddMinutes(-9), now));
            Assert.True(Detection.IsActiveDownload(".PART", now, now));
            Assert.False(Detection.IsActiveDownload(".crdownload", now.AddMinutes(-11), now));
            Assert.False(Detection.IsActiveDownload(".zip", now, now));
        }

        [Fact]
        public void 추가한_앱은_실행_파일_이름으로_감지한다()
        {
            var added = Trigger.ForApp(@"C:\Program Files\OBS\obs64.exe", " OBS Studio ");
            Assert.Equal("app:obs64", added.Id); Assert.Equal("OBS Studio", added.Name); Assert.False(added.BuiltIn);
            Assert.Equal(new[] { "obs64" }, added.ProcessNames);
            Assert.Equal("obs64", Trigger.ForApp("obs64", null).Name);
        }
    }
}
