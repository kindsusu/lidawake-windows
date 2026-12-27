using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LidAwake.Core;

namespace LidAwake.Ui
{
    /// <summary>
    /// 상태 그림 다섯 개. 16×16 칸 기준이며 패널과 트레이 아이콘이 같은 도형을 쓴다.
    /// 16픽셀에서 흐려지지 않도록 가로·세로 변은 되도록 정수 자리에 둔다.
    /// </summary>
    internal sealed class StateArt
    {
        public const double Box = 16, LineWidth = 1.5;

        private static readonly StateArt Sunrise = new StateArt(
            "M1 12 H15 V14 H1 Z M4 11 A4 4 0 0 1 12 11 Z",
            "M8 2.2 V4.6 M2.4 5.4 L3.9 6.9 M13.6 5.4 L12.1 6.9");
        private static readonly StateArt Sun = new StateArt(
            "M8 4.75 A3.25 3.25 0 1 1 8 11.25 A3.25 3.25 0 1 1 8 4.75 Z",
            "M8 1.2 V2.4 M8 13.6 V14.8 M1.2 8 H2.4 M13.6 8 H14.8 M3.2 3.2 L4.05 4.05 M12.8 3.2 L11.95 4.05 M3.2 12.8 L4.05 11.95 M12.8 12.8 L11.95 11.95");
        private static readonly StateArt Moon = new StateArt(
            "M7 1.6 A6.5 6.5 0 1 0 14.4 9 A5.5 5.5 0 0 1 7 1.6 Z", "");
        // 바퀴 달린 여행 가방. 손잡이만 있는 가방은 작은 크기에서 자물쇠로 보인다.
        private static readonly StateArt Bag = new StateArt(
            "F0 M3 5 H13 V13 H3 Z M6 7 H7 V11 H6 Z M9 7 H10 V11 H9 Z M4 14 H6 V15 H4 Z M10 14 H12 V15 H10 Z",
            "M5.75 5 V1.75 H10.25 V5");
        private static readonly StateArt Warning = new StateArt(
            "F0 M8 2.5 L14.25 13.25 H1.75 Z M7 6 H9 V10 H7 Z M7 11 H9 V12.75 H7 Z",
            "M8 2.5 L14.25 13.25 H1.75 Z");

        private StateArt(string fill, string line) { Fill = Shape(fill); Line = Shape(line); }

        /// <summary>안을 채우는 도형</summary>
        public Geometry Fill { get; }
        /// <summary>둥근 끝 선으로 그리는 도형</summary>
        public Geometry Line { get; }

        public static StateArt For(AwakeIcon icon)
        {
            switch (icon)
            {
                case AwakeIcon.Sunrise: return Sunrise;
                case AwakeIcon.Sun: return Sun;
                case AwakeIcon.Bag: return Bag;
                case AwakeIcon.Warning: return Warning;
                default: return Moon;
            }
        }

        private static Geometry Shape(string data)
        {
            var shape = data.Length == 0 ? Geometry.Empty : Geometry.Parse(data);
            if (shape.CanFreeze) shape.Freeze();
            return shape;
        }
    }

    /// <summary>알림 영역에 넣을 단색 아이콘을 그린다.</summary>
    internal static class TrayArt
    {
        /// <summary>받은 쪽에서 Dispose한다. 아이콘 핸들은 반환한 Icon만 가진다.</summary>
        /// <param name="text">1~3글자. 비어 있지 않으면 그림 대신 크게 쓴다.</param>
        /// <param name="lightTaskbar">작업 표시줄이 밝으면 어두운 색으로 그린다.</param>
        public static System.Drawing.Icon Render(AwakeIcon icon, string text, int pixels, bool lightTaskbar)
        {
            pixels = Math.Max(16, Math.Min(256, pixels));
            var ink = new SolidColorBrush(lightTaskbar ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White);
            ink.Freeze();

            var visual = new DrawingVisual();
            using (var canvas = visual.RenderOpen())
                if (!DrawText(canvas, text, pixels, ink)) DrawArt(canvas, StateArt.For(icon), pixels, ink);

            var bitmap = new RenderTargetBitmap(pixels, pixels, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var data = new byte[pixels * pixels * 4];
            bitmap.CopyPixels(data, pixels * 4, 0);
            return ToIcon(data, pixels);
        }

        private static void DrawArt(DrawingContext canvas, StateArt art, int pixels, Brush ink)
        {
            var pen = new Pen(ink, StateArt.LineWidth)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
            };
            pen.Freeze();
            canvas.PushTransform(new ScaleTransform(pixels / StateArt.Box, pixels / StateArt.Box));
            canvas.DrawGeometry(ink, null, art.Fill);
            canvas.DrawGeometry(null, pen, art.Line);
            canvas.Pop();
        }

        /// <summary>글자를 칸에 꽉 차게 그리고 아래에 지평선을 긋는다. 그릴 글자가 없으면 false</summary>
        private static bool DrawText(DrawingContext canvas, string text, int pixels, Brush ink)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var face = new Typeface(new FontFamily("Segoe UI, Malgun Gothic"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var shape = new FormattedText(text.Trim(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 64, ink, 1.0)
                .BuildGeometry(new System.Windows.Point(0, 0));
            var box = shape.Bounds;
            if (box.IsEmpty || box.Width <= 0 || box.Height <= 0) return false;

            var line = Math.Max(1, (int)Math.Round(pixels / 16.0));
            var top = pixels - 2 * line;
            var room = top - line - line;
            // 폭이 넘치면 글자를 조금 좁힌다. 너무 눌린 글자가 되지 않도록 높이도 함께 줄인다.
            var down = room / box.Height;
            var across = Math.Min(down, pixels / box.Width);
            down = Math.Min(down, across * 1.3);
            var height = Math.Max(1, Math.Floor(box.Height * down));
            down = height / box.Height;

            var fit = new Matrix(across, 0, 0, down, (pixels - box.Width * across) / 2 - box.X * across, top - line - height - box.Y * down);
            canvas.PushTransform(new MatrixTransform(fit));
            canvas.DrawGeometry(ink, null, shape);
            canvas.Pop();
            canvas.DrawRectangle(ink, null, new Rect(line, top, pixels - 2 * line, line));
            return true;
        }

        /// <summary>
        /// 픽셀을 .ico 형식으로 만들어 읽는다. Bitmap.GetHicon과 달리 따로 지워야 할 핸들이 생기지 않는다.
        /// </summary>
        /// <param name="data">위에서 아래로, 투명도를 곱한 BGRA</param>
        private static System.Drawing.Icon ToIcon(byte[] data, int size)
        {
            var maskStride = (size + 31) / 32 * 4;
            var pixelBytes = size * size * 4;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                // 파일 머리와 그림 하나의 목록
                writer.Write((short)0); writer.Write((short)1); writer.Write((short)1);
                writer.Write((byte)(size == 256 ? 0 : size)); writer.Write((byte)(size == 256 ? 0 : size));
                writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((short)1); writer.Write((short)32);
                writer.Write(40 + pixelBytes + maskStride * size); writer.Write(22);
                // BITMAPINFOHEADER. 높이는 그림과 마스크를 합친 값이다.
                writer.Write(40); writer.Write(size); writer.Write(size * 2);
                writer.Write((short)1); writer.Write((short)32);
                writer.Write(0); writer.Write(pixelBytes);
                writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);

                for (var y = size - 1; y >= 0; y--)
                    for (var x = 0; x < size; x++)
                    {
                        var at = (y * size + x) * 4;
                        int alpha = data[at + 3];
                        for (var c = 0; c < 3; c++)
                            writer.Write((byte)(alpha == 0 ? 0 : Math.Min(255, (data[at + c] * 255 + alpha / 2) / alpha)));
                        writer.Write((byte)alpha);
                    }
                for (var y = size - 1; y >= 0; y--)
                {
                    var row = new byte[maskStride];
                    for (var x = 0; x < size; x++)
                        if (data[(y * size + x) * 4 + 3] == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
                    writer.Write(row);
                }
                writer.Flush();
                stream.Position = 0;
                return new System.Drawing.Icon(stream, size, size);
            }
        }
    }
}
