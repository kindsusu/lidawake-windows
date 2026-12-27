using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;
using LidAwake.Core;

namespace LidAwake.Ui
{
    /// <summary>글자 하나를 받는 명령. 언제나 누를 수 있고, 할 수 없는 일은 받은 쪽에서 거절한다.</summary>
    internal sealed class TextCommand : ICommand
    {
        private readonly Action<string> run;
        public TextCommand(Action<string> run) { this.run = run; }
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) { if (parameter is string text) run(text); }
    }

    /// <summary>작업 프로필 화면의 한 줄</summary>
    internal sealed class ProfileChoice : INotifyPropertyChanged
    {
        private static readonly PropertyChangedEventArgs Everything = new PropertyChangedEventArgs(string.Empty);

        public ProfileChoice(string name, ICommand pick) { Name = name; Pick = pick; }

        public event PropertyChangedEventHandler? PropertyChanged;
        public string Name { get; }
        public ICommand Pick { get; }
        public string Summary { get; private set; } = "";
        public string Description => Words.Keep(Summary);
        public bool Selected { get; private set; }
        public string Spoken => Name + (Selected ? ", 적용 중" : "") + (Summary.Length == 0 ? "" : ", " + Summary);
        public string Glyph
        {
            get
            {
                switch (Name)
                {
                    case "개발": return "\uE756";
                    case "다운로드": return "\uE896";
                    case "회의": return "\uE714";
                    default: return "\uE805";
                }
            }
        }

        public void Set(string summary, bool selected)
        {
            if (Summary == summary && Selected == selected) return;
            Summary = summary;
            Selected = selected;
            PropertyChanged?.Invoke(this, Everything);
        }
    }

    /// <summary>PanelData를 화면에 놓을 글과 상태로 바꾼다. XAML은 이 값만 읽는다.</summary>
    internal sealed class PanelModel : INotifyPropertyChanged
    {
        public const string Home = "home", HistoryPage = "history", ProfilesPage = "profiles", JobsPage = "jobs", ProtectionPage = "protection";
        private static readonly PropertyChangedEventArgs Everything = new PropertyChangedEventArgs(string.Empty);

        private PanelData data = new PanelData();
        private string page = Home;

        public PanelModel(Action<string> send, Action<string> go)
        {
            Send = new TextCommand(send);
            Go = new TextCommand(go);
            var pick = new TextCommand(name => { go(Home); send("profile:" + name); });
            Profiles = AwakeProfile.Names.Select(n => new ProfileChoice(n, pick)).ToArray();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public ICommand Send { get; }
        public ICommand Go { get; }
        public IReadOnlyList<ProfileChoice> Profiles { get; }

        /// <summary>
        /// 값이 같아도 모두 다시 알린다. 앱이 변경을 거절했을 때 스위치가 실제 상태로 돌아가야 한다.
        /// 목록은 내용이 같으면 그대로 두어 키보드 초점이 사라지지 않게 한다.
        /// </summary>
        public void Set(PanelData next)
        {
            data = next;
            Jobs = Keep(Jobs, next.Jobs);
            FirstJobs = Keep(FirstJobs, next.Jobs.Take(2));
            History = Keep(History, next.History);
            foreach (var choice in Profiles)
                choice.Set(next.ProfileSummaries.TryGetValue(choice.Name, out var summary) ? summary : "", choice.Name == next.Profile);
            PropertyChanged?.Invoke(this, Everything);
        }

        private static IReadOnlyList<string> Keep(IReadOnlyList<string> shown, IEnumerable<string> next)
        {
            var list = next.Select(Words.Keep).ToArray();
            return shown.SequenceEqual(list) ? shown : list;
        }

        private static string? Tip(string text) => text.Length == 0 ? null : text;

        // ---- 화면 이동 ----

        public string Page
        {
            get => page;
            set { page = value; PropertyChanged?.Invoke(this, Everything); }
        }

        public bool IsHome => page == Home;
        public bool IsSub => page != Home;
        public bool IsHistory => page == HistoryPage;
        public bool IsProfiles => page == ProfilesPage;
        public bool IsJobs => page == JobsPage;
        public bool IsProtection => page == ProtectionPage;
        public string PageTitle => IsHistory ? "최근 기록" : IsProfiles ? "작업 프로필" : IsJobs ? "연결한 작업"
            : IsProtection ? "배터리·발열 보호" : "깨어있기";
        public string FooterPage => IsHome ? HistoryPage : Home;
        public string FooterText => IsHome ? "최근 기록" : "메인으로";
        public string FooterGlyph => IsHome ? "\uE81C" : "\uE76B";

        // ---- 머리 ----

        public string Title => Words.Keep(data.Title);
        public string Detail => Words.Keep(data.Detail);
        public StateArt Art => StateArt.For(data.Icon);
        public bool Attention => data.Warning || data.NeedsRecovery;
        public bool Active => data.Active;
        public bool Display => data.Display;
        public bool Smart => data.Smart;
        public bool Hotkeys => data.Hotkeys;
        /// <summary>이동 모드와 복구 중에는 켜기·타이머·프로필을 보이지 않는다.</summary>
        public bool AllowSession => !data.Travel && !data.NeedsRecovery;

        // ---- 상태 카드: 복구 → 이동 → 타이머 → 작업 → 자동·수동·꺼짐 순서로 하나만 보인다 ----

        public bool ShowRecovery => data.NeedsRecovery;
        public bool ShowRelease => data.NeedsRecovery && data.Active;
        public bool ShowTravel => !data.NeedsRecovery && data.Travel;
        public bool ShowTimer => AllowSession && data.Active && data.Mode == SessionMode.Timer;
        public bool ShowJobs => AllowSession && data.Active && !ShowTimer && Linked;
        public bool ShowHeading => !ShowTimer && !ShowJobs;
        private bool Linked => data.Mode == SessionMode.Jobs || data.Jobs.Count > 0;
        private bool Auto => data.Active && data.Mode == SessionMode.Auto;

        public string Heading => ShowRecovery ? "잠자기 설정 복구 필요" : ShowTravel ? "자동 켜기 일시 중지"
            : Auto ? "자동 켜기" : data.Active ? "직접 끌 때까지 유지" : "유지 시간 또는 작업 선택";
        public string HeadingGlyph => ShowHeading && !ShowRecovery && !ShowTravel && Auto ? "\uE945" : "";
        public bool HasHeadingGlyph => HeadingGlyph.Length > 0;
        public bool HasHeadingArt => !HasHeadingGlyph;
        public StateArt HeadingArt => StateArt.For(ShowRecovery ? AwakeIcon.Warning : ShowTravel ? AwakeIcon.Bag
            : data.Active ? AwakeIcon.Sun : AwakeIcon.Moon);

        public string TimeLeft => data.TimeLeft.Length == 0 ? "1분 미만" : data.TimeLeft;

        public string Caption => Words.Keep(FirstLine);
        public string Caption2 => Words.Keep(SecondLine);

        private string FirstLine
        {
            get
            {
                if (ShowRecovery) return "지금은 덮개를 닫아도 잠들지 않을 수 있습니다. 먼저 '복구 다시 시도'를 누르세요.";
                if (ShowTravel)
                    return data.OtherAwake.Length > 0 ? data.OtherAwake
                        : "노트북이 잠들었는지 확인한 뒤 가방에 넣으세요. 이동 모드를 해제하면 자동 켜기를 다시 사용할 수 있습니다.";
                if (ShowTimer) return data.EndLabel;
                if (ShowJobs) return data.Jobs.Count == 0 ? "연결한 작업의 상태를 확인하고 있습니다." : "";
                return data.AutoReason;
            }
        }

        private string SecondLine
        {
            get
            {
                if (ShowRecovery) return "계속 이 화면이 나오면 제어판 → 전원 옵션 → '덮개를 닫으면 수행되는 작업 선택'에서 '절전'으로 바꾸세요.";
                if (ShowTimer || ShowJobs) return "";
                if (ShowTravel) return data.OtherAwake.Length > 0 ? "노트북이 잠들었는지 확인한 뒤 가방에 넣으세요." : "";
                if (!data.Active && data.OtherAwake.Length > 0) return data.OtherAwake;
                if (data.AutoReason.Length > 0) return "";
                return data.Active ? "자동 감지로 바꾸려면 설정을 여세요." : "작업을 연결하면 마지막 작업이 끝날 때까지 깨어 있습니다.";
            }
        }

        public string Caution => Words.Keep(data.Caution);
        public bool HasCaution => data.Caution.Length > 0;

        // ---- 연결한 작업 ----

        public IReadOnlyList<string> Jobs { get; private set; } = new string[0];
        public IReadOnlyList<string> FirstJobs { get; private set; } = new string[0];
        public bool NoJobs => data.Jobs.Count == 0;
        public bool HasMoreJobs => data.Jobs.Count > 2;
        public string MoreJobs => $"외 {data.Jobs.Count - 2}개 모두 보기";

        // ---- 유지 시간 ----

        public string TimeHeading => Linked ? "타이머로 바꾸기" : "유지 시간";
        public bool CanLinkJobs => !Linked;
        /// <summary>"계속" 버튼의 강조. Pill 모양이 Tag 값을 읽는다.</summary>
        public string ForeverTag => data.Active && data.Mode == SessionMode.Manual ? "primary" : "";

        // ---- 줄과 하위 화면 ----

        public string Profile => Words.Keep(data.Profile);
        public string? ProfileTip => Tip(data.Profile);
        /// <summary>좁은 칸이라 배터리와 발열을 한 줄씩 보여 준다.</summary>
        public string Protection => Words.Keep(data.Protection.Replace(" · ", "\n"));
        public string? ProtectionTip => Tip(data.Protection);
        public string ProtectionText => Words.Keep(data.ProtectionDetail);
        public string Estimate => Words.Keep(data.Estimate);
        public bool HasEstimate => data.Estimate.Length > 0;
        public string EstimateText => Words.Keep(data.Estimate.Length == 0 ? "배터리 상태를 확인하는 중입니다." : data.Estimate);
        public string TodayText => Words.Keep(data.Today.Length == 0 ? "아직 사용 기록이 없습니다." : data.Today);
        public IReadOnlyList<string> History { get; private set; } = new string[0];
        public string HistoryEmpty => data.History.Count == 0 ? Words.Keep("켜거나 끈 시각과 이유가 여기에 표시됩니다.") : "";
    }
}
