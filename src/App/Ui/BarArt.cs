using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LidAwake.Core;

namespace LidAwake.Ui
{
    /// <summary>작업 표시줄 막대에 보일 내용과 색. 화면 스레드에서 만들어 막대 스레드로 넘긴다.</summary>
    internal sealed class BarLook : IEquatable<BarLook>
    {
        private BarLook(PanelData data) { Icon = data.BarWarning ? AwakeIcon.Warning : data.Icon; Time = data.BarTime; Tip = data.BarText + " · " + data.BarDetail; }

        /// <summary>덮개를 닫기 전에 확인할 것이 있으면 세모</summary>
        public AwakeIcon Icon { get; }
        /// <summary>그림 옆의 남은 시간. 없으면 그림만 보인다.</summary>
        public string Time { get; }
        /// <summary>마우스를 올리면 보이는 말</summary>
        public string Tip { get; }
        public Color Ink { get; private set; }
        /// <summary>말풍선과, 끌어 옮기는 동안 따라다니는 막대의 바탕</summary>
        public Color Back { get; private set; }

        /// <summary>지금 작업 표시줄의 밝기에 맞춘다.</summary>
        public static BarLook Now(PanelData data) => SystemParameters.HighContrast
            ? new BarLook(data) { Ink = SystemColors.WindowTextColor, Back = SystemColors.WindowColor }
            : On(data, Theme.TaskbarLight);

        internal static BarLook On(PanelData data, bool light) => light
            ? new BarLook(data) { Ink = Color.FromRgb(0x1A, 0x1A, 0x1A), Back = Color.FromRgb(0xF3, 0xF3, 0xF3) }
            : new BarLook(data) { Ink = Colors.White, Back = Color.FromRgb(0x20, 0x20, 0x20) };

        public bool Equals(BarLook? other) => other != null && Icon == other.Icon && Time == other.Time && Tip == other.Tip && Ink == other.Ink && Back == other.Back;
        public override bool Equals(object? other) => Equals(other as BarLook);
        public override int GetHashCode() => (Icon, Time, Tip, Ink).GetHashCode();
    }

    internal enum BarMode { Rest, Hover, Dragged }

    /// <summary>막대를 그린다. 맥판의 메뉴 막대처럼 한 가지 색의 상태 그림 하나이고, 시간을 정해 켰을 때만 옆에 남은 시간을 쓴다.</summary>
    internal static class BarArt
    {
        /// <summary>100% 배율에서의 크기. 그림 칸의 폭과 막대의 높이</summary>
        public const double Cell = 32, Height = 40;
        private const double Art = 18, TimeLeft = Cell - 4, TimeEnd = 10, TextSize = 12;
        private static readonly FontFamily Family = new FontFamily("Segoe UI, Malgun Gothic");

        /// <summary>내용에 맞는 폭(픽셀)</summary>
        public static int Width(BarLook look, double scale) => (int)Math.Ceiling(look.Time.Length == 0 ? Cell * scale
            : (TimeLeft + TimeEnd) * scale + WriteTime(null, look, scale, new Point()));

        public static BitmapSource Draw(BarLook look, int width, int height, double scale, BarMode mode) => Render(width, height, canvas =>
        {
            // 완전히 투명한 점은 누름이 뒤로 빠져나간다. 거의 보이지 않는 색을 깔아 막대 어디를 눌러도 받는다.
            canvas.DrawRectangle(Paint(Color.FromArgb(1, 0, 0, 0)), null, new Rect(0, 0, width, height));
            var plate = new Rect(0.5, 0.5, width - 1, height - 1);
            if (mode == BarMode.Dragged) canvas.DrawRoundedRectangle(Paint(look.Back), Outline(look.Ink, 0x80, 1), plate, 4 * scale, 4 * scale);
            else if (mode == BarMode.Hover) canvas.DrawRoundedRectangle(Paint(Fade(look.Ink, 0x1C)), null, plate, 4 * scale, 4 * scale);

            var art = StateArt.For(look.Icon);
            var grow = Art / StateArt.Box * scale;
            canvas.PushTransform(new MatrixTransform(grow, 0, 0, grow, Math.Round((Cell - Art) / 2 * scale), Math.Round((height - Art * scale) / 2)));
            canvas.DrawGeometry(Paint(look.Ink), null, art.Fill);
            canvas.DrawGeometry(null, Outline(look.Ink, 0xFF, StateArt.LineWidth), art.Line);
            canvas.Pop();

            if (look.Time.Length > 0) WriteTime(canvas, look, scale, new Point(Math.Round(TimeLeft * scale), Math.Round((height - Digit("0", look, scale).Height) / 2)));
        });

        /// <summary>숫자마다 같은 폭을 주며 시간을 쓴다. 이 글꼴은 1이 좁아, 그냥 쓰면 1분마다 막대의 폭이 바뀐다.</summary>
        /// <returns>시간이 차지한 폭</returns>
        private static double WriteTime(DrawingContext? canvas, BarLook look, double scale, Point at)
        {
            var slot = Enumerable.Range(0, 10).Max(n => Digit(n.ToString(CultureInfo.InvariantCulture), look, scale).Width);
            var x = 0.0;
            foreach (var letter in look.Time)
            {
                var one = Digit(letter.ToString(), look, scale);
                var room = char.IsDigit(letter) ? slot : one.Width;
                canvas?.DrawText(one, new Point(at.X + x + Math.Round((room - one.Width) / 2), at.Y));
                x += room;
            }
            return x;
        }

        private static FormattedText Digit(string text, BarLook look, double scale) => Line(text, FontWeights.SemiBold, look.Ink, scale);

        /// <summary>마우스를 올리면 막대 위에 뜨는 말풍선</summary>
        public static BitmapSource DrawTip(BarLook look, double scale)
        {
            var text = Line(look.Tip, FontWeights.Normal, look.Ink, scale);
            int width = (int)Math.Ceiling(text.Width + 18 * scale), height = (int)Math.Ceiling(text.Height + 12 * scale);
            return Render(width, height, canvas =>
            {
                canvas.DrawRoundedRectangle(Paint(look.Back), Outline(look.Ink, 0x50, 1), new Rect(0.5, 0.5, width - 1, height - 1), 4 * scale, 4 * scale);
                canvas.DrawText(text, new Point(Math.Round(9 * scale), Math.Round(6 * scale)));
            });
        }

        private static BitmapSource Render(int width, int height, Action<DrawingContext> draw)
        {
            var visual = new DrawingVisual();
            using (var canvas = visual.RenderOpen()) draw(canvas);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            return bitmap;
        }

        private static FormattedText Line(string text, FontWeight weight, Color color, double scale) => new FormattedText(text, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface(Family, FontStyles.Normal, weight, FontStretches.Normal), TextSize * scale, Paint(color), null, TextFormattingMode.Display, 1);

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
