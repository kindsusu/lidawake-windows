using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LidAwake.Core;

namespace LidAwake.Ui
{
    /// <summary>작업 표시줄 막대에 보일 내용과 색. 화면 스레드에서 만들어 막대 스레드로 넘긴다.</summary>
    internal sealed class BarLook : IEquatable<BarLook>
    {
        private BarLook(PanelData data) { Warning = data.BarWarning; Icon = Warning ? AwakeIcon.Warning : data.Icon; Text = data.BarText; Detail = data.BarDetail; }

        public AwakeIcon Icon { get; }
        /// <summary>아이콘을 주의 색으로 그릴지. 색을 못 보더라도 세모 모양과 글자로 알 수 있다.</summary>
        public bool Warning { get; }
        public string Text { get; }
        public string Detail { get; }
        public Color Ink { get; private set; }
        public Color Alert { get; private set; }
        /// <summary>끌어 옮기는 동안 따라다니는 막대의 바탕</summary>
        public Color Back { get; private set; }

        /// <summary>지금 작업 표시줄의 밝기에 맞춘다.</summary>
        public static BarLook Now(PanelData data) => SystemParameters.HighContrast
            ? new BarLook(data) { Ink = SystemColors.WindowTextColor, Alert = SystemColors.WindowTextColor, Back = SystemColors.WindowColor }
            : On(data, Theme.TaskbarLight);

        internal static BarLook On(PanelData data, bool light) => light
            ? new BarLook(data) { Ink = Color.FromRgb(0x1A, 0x1A, 0x1A), Alert = Color.FromRgb(0xA5, 0x4B, 0x04), Back = Color.FromRgb(0xF3, 0xF3, 0xF3) }
            : new BarLook(data) { Ink = Colors.White, Alert = Color.FromRgb(0xFF, 0xAB, 0x47), Back = Color.FromRgb(0x20, 0x20, 0x20) };

        public bool Equals(BarLook? other) => other != null && Icon == other.Icon && Text == other.Text && Detail == other.Detail
            && Ink == other.Ink && Alert == other.Alert && Back == other.Back;
        public override bool Equals(object? other) => Equals(other as BarLook);
        public override int GetHashCode() => (Icon, Text, Detail, Ink).GetHashCode();
    }

    internal enum BarMode { Rest, Hover, Dragged }

    /// <summary>막대를 그린다. 상태 그림 옆에 두 줄(남은 시간·덮개를 닫아도 되는지)을 쓴다.</summary>
    internal static class BarArt
    {
        /// <summary>100% 배율에서의 크기. 내용이 바뀌어도 폭은 그대로 두어 옆 막대가 밀리지 않게 한다.</summary>
        public const double Width = 132, Height = 40;
        private const double Side = 8, Art = 18, TextLeft = 34, OneLine = 36;
        private static readonly FontFamily Family = new FontFamily("Segoe UI, Malgun Gothic");

        public static BitmapSource Draw(BarLook look, int width, int height, double scale, BarMode mode)
        {
            var visual = new DrawingVisual();
            using (var canvas = visual.RenderOpen()) Draw(canvas, look, width, height, scale, mode);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            return bitmap;
        }

        private static void Draw(DrawingContext canvas, BarLook look, int width, int height, double scale, BarMode mode)
        {
            // 완전히 투명한 점은 누름이 뒤로 빠져나간다. 거의 보이지 않는 색을 깔아 막대 어디를 눌러도 받는다.
            canvas.DrawRectangle(Paint(Color.FromArgb(1, 0, 0, 0)), null, new Rect(0, 0, width, height));
            var plate = new Rect(0.5, 0.5, width - 1, height - 1);
            if (mode == BarMode.Dragged) canvas.DrawRoundedRectangle(Paint(look.Back), Outline(look.Ink, 0x80, 1), plate, 4 * scale, 4 * scale);
            else if (mode == BarMode.Hover) canvas.DrawRoundedRectangle(Paint(Fade(look.Ink, 0x1C)), null, plate, 4 * scale, 4 * scale);

            var art = StateArt.For(look.Icon);
            var ink = look.Warning ? look.Alert : look.Ink;
            var grow = Art / StateArt.Box * scale;
            canvas.PushTransform(new MatrixTransform(grow, 0, 0, grow, Math.Round(Side * scale), Math.Round((height - Art * scale) / 2)));
            canvas.DrawGeometry(Paint(ink), null, art.Fill);
            canvas.DrawGeometry(null, Outline(ink, 0xFF, StateArt.LineWidth), art.Line);
            canvas.Pop();

            var room = width - (TextLeft + Side / 2) * scale;
            var first = Line(look.Text, 12 * scale, FontWeights.SemiBold, look.Ink, room);
            var second = Line(look.Detail, 12 * scale, look.Warning ? FontWeights.SemiBold : FontWeights.Normal, look.Ink, room);
            // 낮은 작업 표시줄에는 한 줄만 들어간다. 덮개를 닫으면 안 되는 상태면 남은 시간보다 그 말이 먼저다.
            if (height < OneLine * scale) { if (look.Warning || look.Icon == AwakeIcon.Sun) first = second; second = null; }
            var top = Math.Round((height - first.Height - (second?.Height ?? 0)) / 2);
            canvas.DrawText(first, new Point(Math.Round(TextLeft * scale), top));
            if (second != null) canvas.DrawText(second, new Point(Math.Round(TextLeft * scale), Math.Round(top + first.Height)));
        }

        /// <summary>한 줄 글자. 자리를 넘치면 잘라 내지 않고 조금 작게 쓴다.</summary>
        internal static FormattedText Line(string text, double size, FontWeight weight, Color color, double room)
        {
            var line = Set(size);
            return line.Width <= room ? line : Set(size * room / line.Width);

            FormattedText Set(double em) => new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(Family, FontStyles.Normal, weight, FontStretches.Normal), em, Paint(color), null, TextFormattingMode.Display, 1);
        }

        /// <summary>100% 배율에서 글자가 쓸 수 있는 폭</summary>
        internal static double Room => Width - TextLeft - Side / 2;

        private static Color Fade(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

        private static Brush Paint(Color color) { var brush = new SolidColorBrush(color); brush.Freeze(); return brush; }

        private static Pen Outline(Color color, byte alpha, double width)
        {
            var pen = new Pen(Paint(Fade(color, alpha)), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            pen.Freeze();
            return pen;
        }
    }
}
