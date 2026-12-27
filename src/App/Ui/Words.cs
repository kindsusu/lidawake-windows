using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace LidAwake.Ui
{
    /// <summary>
    /// WPF는 한글을 아무 글자에서나 줄을 바꾼다("되돌립니/다"). 붙어 있는 글자 사이에 폭이 없는 연결 문자를 넣어 띄어쓰기에서만 바뀌게 한다.
    /// </summary>
    internal static class Words
    {
        private const char Joiner = '\u2060';

        internal static bool Hangul(char c) => c >= '\uAC00' && c <= '\uD7A3';

        public static string Keep(string text)
        {
            if (!text.Any(Hangul)) return text;
            var result = new StringBuilder(text.Length * 2);
            for (var i = 0; i < text.Length; i++)
            {
                if (i > 0 && (Hangul(text[i]) || Hangul(text[i - 1])) && !char.IsWhiteSpace(text[i]) && !char.IsWhiteSpace(text[i - 1])
                    && text[i] != Joiner && text[i - 1] != Joiner && text[i - 1] != '-') result.Append(Joiner);
                result.Append(text[i]);
            }
            return result.ToString();
        }

        /// <summary>XAML에 적어 둔 고정 글을 처리한다. 값이 연결된 글은 PanelModel이 처리한다.</summary>
        public static void Settle(DependencyObject root)
        {
            if (root is TextBlock block && block.Text.Length > 0 && !BindingOperations.IsDataBound(block, TextBlock.TextProperty)) block.Text = Keep(block.Text);
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().ToList()) Settle(child);
        }
    }
}
