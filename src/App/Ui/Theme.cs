using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LidAwake.Ui
{
    /// <summary>Windows의 밝은·어두운·고대비 설정을 읽어 화면 색을 정한다.</summary>
    internal static class Theme
    {
        internal enum Look { Light, Dark, Contrast }

        private const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private static readonly object Gate = new object();
        private static readonly List<WeakReference<FrameworkElement>> Roots = new List<WeakReference<FrameworkElement>>();

        /// <summary>앱 창의 밝기. 값이 없으면 밝은 모드</summary>
        public static bool AppsLight => Flag("AppsUseLightTheme", true);

        /// <summary>작업 표시줄의 밝기. 값이 없으면 어두운 모드</summary>
        public static bool TaskbarLight => Flag("SystemUsesLightTheme", false);

        /// <summary>시험에서 모양을 고정할 때만 쓴다.</summary>
        internal static Look? Forced { get; set; }

        private static Look Current => Forced ?? (SystemParameters.HighContrast ? Look.Contrast : AppsLight ? Look.Light : Look.Dark);

        /// <summary>색 설정이 바뀌었을 때 부른다. 열려 있는 창의 색도 바꾼다.</summary>
        public static void Refresh()
        {
            Repaint();
            // 고대비 값은 WPF가 따로 갱신하므로, 같은 메시지를 WPF가 처리한 뒤 한 번 더 맞춘다.
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(Repaint), DispatcherPriority.ApplicationIdle);
        }

        /// <summary>창의 맨 위 요소에 색과 모양을 넣고, 이후의 색 변경을 받게 한다.</summary>
        internal static void Apply(FrameworkElement root)
        {
            var parts = root.Resources.MergedDictionaries;
            parts.Insert(0, Palette(Current));
            parts.Add((ResourceDictionary)Load("Styles"));
            lock (Gate)
            {
                Roots.RemoveAll(r => !r.TryGetTarget(out _));
                Roots.Add(new WeakReference<FrameworkElement>(root));
            }
        }

        /// <summary>리소스로 넣은 XAML을 읽는다.</summary>
        internal static object Load(string name)
        {
            using (var stream = typeof(Theme).Assembly.GetManifestResourceStream("Ui." + name + ".xaml"))
            {
                if (stream == null) throw new InvalidOperationException("화면 파일이 없습니다: " + name);
                var loaded = XamlReader.Load(stream);
                if (loaded is FrameworkElement root) Words.Settle(root);
                return loaded;
            }
        }

        private static void Repaint()
        {
            var live = new List<FrameworkElement>();
            lock (Gate)
                foreach (var entry in Roots)
                    if (entry.TryGetTarget(out var root)) live.Add(root);
            foreach (var root in live)
            {
                if (root.CheckAccess()) Paint(root);
                else if (!root.Dispatcher.HasShutdownStarted) root.Dispatcher.BeginInvoke(new Action(() => Paint(root)));
            }
        }

        private static void Paint(FrameworkElement root)
        {
            var parts = root.Resources.MergedDictionaries;
            if (parts.Count > 0) parts[0] = Palette(Current);
        }

        private static bool Flag(string name, bool fallback)
        {
            try { return Registry.GetValue(Personalize, name, null) is int value ? value != 0 : fallback; }
            catch (SecurityException) { return fallback; }
            catch (IOException) { return fallback; }
        }

        private static ResourceDictionary Palette(Look look)
        {
            var colors = new ResourceDictionary();
            void Add(string name, uint light, uint dark, Color contrast)
            {
                var brush = new SolidColorBrush(look == Look.Contrast ? contrast : Rgb(look == Look.Light ? light : dark));
                brush.Freeze();
                colors["Brush." + name] = brush;
            }
            Color window = SystemColors.WindowColor, text = SystemColors.WindowTextColor, face = SystemColors.ControlColor,
                faceText = SystemColors.ControlTextColor, mark = SystemColors.HighlightColor, markText = SystemColors.HighlightTextColor,
                gray = SystemColors.GrayTextColor;

            // 글자 대비는 놓이는 바탕마다 4.5:1 이상, 스위치와 입력 칸의 테두리는 3:1 이상이다.
            Add("Surface", 0xF3F5FA, 0x20232D, window);
            Add("Edge", 0xCDD2DE, 0x434859, text);
            Add("Line", 0xDCE0EA, 0x383D4B, text);
            Add("Card", 0xFFFFFF, 0x2B2F3B, window);
            Add("CardLine", 0xDCE0EA, 0x3A3F4E, text);
            Add("WarnCard", 0xFFF1DF, 0x43351F, window);
            Add("WarnLine", 0xE9C79B, 0x6B5530, text);
            Add("Text", 0x191C24, 0xF3F4F8, text);
            Add("Muted", 0x4B5060, 0xBEC3D0, text);
            Add("Disabled", 0x8A90A0, 0x7C8293, gray);
            Add("Success", 0x04603F, 0x7DE8C7, text);
            Add("Caution", 0x8A3B03, 0xFFC97D, text);
            Add("Accent", 0x0D4FBF, 0x8CC1FF, text);
            Add("Link", 0x0D4FBF, 0x8CC1FF, SystemColors.HotTrackColor);
            Add("Primary", 0x1759C7, 0x2C69DB, mark);
            Add("PrimaryHover", 0x134DB0, 0x346FDD, mark);
            Add("PrimaryPressed", 0x0F4196, 0x1F57C2, mark);
            Add("OnPrimary", 0xFFFFFF, 0xFFFFFF, markText);
            Add("Control", 0xFFFFFF, 0x3A3F4E, face);
            Add("ControlText", 0x191C24, 0xF3F4F8, faceText);
            Add("ControlLine", 0xCDD2DE, 0x4C5265, faceText);
            Add("ControlHover", 0xF0F3F9, 0x454B5C, face);
            Add("ControlHoverLine", 0xB4BBCB, 0x5C6379, mark);
            Add("ControlPressed", 0xE2E7F1, 0x323745, face);
            Add("Hover", 0xE6EAF3, 0x303543, window);
            Add("HoverLine", 0xE6EAF3, 0x303543, mark);
            Add("Pressed", 0xDAE0EC, 0x3A4050, window);
            Add("MenuHover", 0xE2E7F1, 0x363B4A, mark);
            Add("MenuHoverText", 0x191C24, 0xF3F4F8, markText);
            Add("SwitchOff", 0xFFFFFF, 0x20232D, window);
            Add("SwitchOffLine", 0x666C7D, 0xA6ACBC, text);
            Add("SwitchOn", 0x1759C7, 0x3B78E7, mark);
            Add("Field", 0xFFFFFF, 0x191C24, window);
            Add("FieldLine", 0x7D8394, 0x8C92A3, text);
            Add("Focus", 0x191C24, 0xFFFFFF, mark);
            Add("Thumb", 0x868C9C, 0x6C7283, text);
            colors["Shadow"] = look == Look.Contrast ? 0.0 : 1.0;
            return colors;
        }

        private static Color Rgb(uint value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }
}
