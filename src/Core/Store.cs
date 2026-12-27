using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace LidAwake.Core
{
    /// <summary>이름 붙은 글 조각을 저장하는 곳. 앱은 파일, 시험은 메모리를 쓴다.</summary>
    public interface ITextStore
    {
        string? Read(string name);
        bool Write(string name, string text);
        void Delete(string name);
    }

    public static class Json
    {
        private static DataContractJsonSerializer Serializer(Type type) =>
            new DataContractJsonSerializer(type, new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });

        public static string Write<T>(T value)
        {
            using (var buffer = new MemoryStream())
            {
                Serializer(typeof(T)).WriteObject(buffer, value);
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }

        /// <summary>읽을 수 없으면 null. 손상된 파일 때문에 앱이 켜지지 않는 일은 없어야 한다.</summary>
        public static T? Read<T>(string? text) where T : class
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                using (var buffer = new MemoryStream(Encoding.UTF8.GetBytes(text!.TrimStart('\uFEFF'))))
                    return Serializer(typeof(T)).ReadObject(buffer) as T;
            }
            catch (Exception e) when (e is SerializationException || e is InvalidCastException || e is FormatException
                                      || e is OverflowException || e is System.Xml.XmlException) { return null; }
        }
    }

    [DataContract]
    public sealed class NoticeOption
    {
        [DataMember] public bool Enabled { get; set; } = true;
        [DataMember] public bool Sound { get; set; } = true;
        /// <summary>0이면 기본 중요도</summary>
        [DataMember] public int Priority { get; set; }

        [OnDeserializing] private void Defaults(StreamingContext _) { Enabled = true; Sound = true; }
    }

    [DataContract]
    public sealed class Settings
    {
        public const string FileName = "settings.json";

        public Settings() { Defaults(); Repair(); }

        [DataMember] public bool LidMode { get; set; }
        [DataMember] public bool OnlyOnAC { get; set; }
        [DataMember] public bool KeepDisplay { get; set; }
        [DataMember] public bool BatteryGuard { get; set; }
        [DataMember] public bool HeatGuard { get; set; }
        [DataMember] public bool ShowTime { get; set; }
        [DataMember] public bool AutoMode { get; set; }
        [DataMember] public bool Smart { get; set; }
        [DataMember] public bool Travel { get; set; }
        [DataMember] public bool Hotkeys { get; set; }
        [DataMember] public bool WarnEnabled { get; set; }
        [DataMember] public bool SoundEnabled { get; set; }
        [DataMember] public bool Deduplicate { get; set; }
        [DataMember] public bool Quiet { get; set; }
        /// <summary>덮개 설정을 바꿔도 되는지 처음 한 번 물었는가</summary>
        [DataMember] public bool Introduced { get; set; }
        /// <summary>작업 표시줄 막대를 보일지, 어느 화면의 어디에 둘지. 화면이 빈 글이면 주 화면, 자리가 없으면 시계 쪽 끝</summary>
        [DataMember] public bool ShowBar { get; set; }
        [DataMember] public string BarScreen { get; set; } = "";
        [DataMember] public int? BarX { get; set; }
        [DataMember] public string NtfyTopic { get; set; } = "";
        [DataMember] public string LastProfile { get; set; } = "";
        [DataMember] public Dictionary<string, AwakeProfile> Profiles { get; set; } = new Dictionary<string, AwakeProfile>();
        [DataMember] public Dictionary<string, NoticeOption> Notices { get; set; } = new Dictionary<string, NoticeOption>();
        [DataMember] public List<Trigger> Triggers { get; set; } = new List<Trigger>();

        [OnDeserializing] private void BeforeRead(StreamingContext _) => Defaults();
        [OnDeserialized] private void AfterRead(StreamingContext _) => Repair();

        private void Defaults()
        {
            LidMode = BatteryGuard = HeatGuard = ShowTime = ShowBar = AutoMode = WarnEnabled = SoundEnabled = Deduplicate = true;
        }

        private void Repair()
        {
            BarScreen = BarScreen ?? "";
            NtfyTopic = NtfyTopic ?? "";
            LastProfile = LastProfile ?? "";
            Profiles = Profiles ?? new Dictionary<string, AwakeProfile>();
            Notices = Notices ?? new Dictionary<string, NoticeOption>();
            Triggers = Trigger.Merge(Triggers);
        }

        public NoticeOption Notice(NoticeKind kind)
        {
            if (!Notices.TryGetValue(kind.ToString(), out var option) || option == null)
                Notices[kind.ToString()] = option = new NoticeOption();
            return option;
        }

        public AwakeProfile? Profile(string name) =>
            Profiles.TryGetValue(name, out var saved) && saved != null ? saved : AwakeProfile.Default(name);

        public AwakeProfile CurrentProfile() =>
            new AwakeProfile { Lid = LidMode, OnlyAC = OnlyOnAC, Display = KeepDisplay, Auto = AutoMode, Smart = Smart };
    }
}
