using System;
using System.IO;
using System.Linq;
using System.Media;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LidAwake.Core;

namespace LidAwake
{
    /// <summary>덮개가 닫혀 있으면 화면 알림은 볼 수 없어서 소리와 휴대폰으로 알린다.</summary>
    internal static class Alerts
    {
        private const string Server = "https://ntfy.sh";
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        private static readonly object Speaking = new object();

        [DataContract]
        private sealed class Push
        {
            [DataMember(Name = "topic")] public string Topic { get; set; } = "";
            [DataMember(Name = "title")] public string Title { get; set; } = "";
            [DataMember(Name = "message")] public string Message { get; set; } = "";
            [DataMember(Name = "priority")] public int Priority { get; set; }
            [DataMember(Name = "tags")] public string[] Tags { get; set; } = { "sunny" };
        }

        internal static string Body(string topic, string title, string message, int priority) =>
            Json.Write(new Push { Topic = topic, Title = title, Message = message, Priority = priority });

        /// <summary>경고음 뒤에 한국어 음성으로 읽는다. 한국어 음성이 없으면 경고음만 낸다.</summary>
        public static void Speak(string text)
        {
            var thread = new Thread(() =>
            {
                lock (Speaking)
                {
                    try
                    {
                        // 소리 구성표를 '없음'으로 둔 PC에서도 들리게 파일을 직접 재생한다.
                        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Windows Exclamation.wav");
                        if (File.Exists(file)) using (var chime = new SoundPlayer(file)) chime.PlaySync(); else SystemSounds.Exclamation.Play();
                        using (var voice = new SpeechSynthesizer())
                        {
                            var korean = voice.GetInstalledVoices().FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName == "ko");
                            if (korean == null) return;
                            voice.SelectVoice(korean.VoiceInfo.Name);
                            voice.SetOutputToDefaultAudioDevice();
                            voice.Speak(text);
                        }
                    }
                    // 소리 장치가 없거나 음성이 고장 나도 앱과 휴대폰 알림에는 영향이 없어야 한다.
                    catch (Exception e) { Log.Write("소리 알림 실패", e); }
                }
            }) { IsBackground = true, Name = "speech" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public static async Task<bool> PushAsync(string topic, string title, string message, int priority)
        {
            if (!NtfyTopic.Valid(topic)) return false;
            try
            {
                using (var body = new StringContent(Body(topic, title, message, priority), Encoding.UTF8, "application/json"))
                using (var response = await Client.PostAsync(Server, body).ConfigureAwait(false)) return response.IsSuccessStatusCode;
            }
            catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException) { Log.Write("휴대폰 알림 전송 실패: " + e.GetType().Name); return false; }
        }

        public static string RandomTopic() => NtfyTopic.Random(count =>
        {
            var bytes = new byte[count];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return bytes;
        });
    }
}
