using System.Collections.Generic;

namespace LidAwake.Core
{
    public enum AwakeIcon
    {
        /// <summary>해돋이. 덮개를 닫아도 유지되는 것을 확인한 상태</summary>
        Sunrise,
        /// <summary>해. 덮개를 열어 둔 동안만 유지</summary>
        Sun,
        /// <summary>달. 꺼짐</summary>
        Moon,
        /// <summary>가방. 이동 모드</summary>
        Bag,
        /// <summary>삼각형. 확인 필요</summary>
        Warning
    }

    public enum SessionMode { Off, Manual, Timer, Jobs, Auto }

    /// <summary>화면에 보일 내용의 사본. 화면은 이 값만 읽고 전원 설정을 직접 바꾸지 않는다.</summary>
    public sealed class PanelData
    {
        public string Title = "깨어있기 꺼짐";
        public string Detail = "잠자기 방지 해제됨";
        public AwakeIcon Icon = AwakeIcon.Moon;
        public bool Warning, Active, Travel, NeedsRecovery, Display, Hotkeys, Smart;
        public SessionMode Mode;
        /// <summary>"이름 · 프로세스 번호"</summary>
        public IReadOnlyList<string> Jobs = new string[0];
        /// <summary>패널의 큰 글씨. "45분" 또는 "1:23"</summary>
        public string TimeLeft = "";
        /// <summary>트레이 아이콘에 그릴 두 글자. "45", "2h". 표시하지 않으면 빈 글</summary>
        public string TrayTime = "";
        public string EndLabel = "";
        /// <summary>작업 표시줄 막대의 그림 옆에 쓰는 남은 시간. 맥판과 같이 "1:23"(시:분)이고, 시간을 정해 켰을 때만 있다.</summary>
        public string BarTime = "";
        /// <summary>막대에 마우스를 올리면 보이는 말과 화면 읽기 프로그램이 읽는 말. 상태와 덮개를 닫아도 되는지를 알린다.</summary>
        public string BarText = "꺼짐", BarDetail = "깨어있기";
        /// <summary>막대의 그림을 세모로 바꿔 덮개를 닫기 전에 보게 한다.</summary>
        public bool BarWarning;
        /// <summary>적용 중인 프로필 이름. 손으로 바꿨으면 "사용자 설정"</summary>
        public string Profile = "";
        public IReadOnlyDictionary<string, string> ProfileSummaries = new Dictionary<string, string>();
        public string Estimate = "", Today = "", AutoReason = "", OtherAwake = "", Protection = "", ProtectionDetail = "";
        /// <summary>이 노트북에서 알아 둘 한계. 없으면 빈 글</summary>
        public string Caution = "";
        public IReadOnlyList<string> History = new string[0];
    }
}
