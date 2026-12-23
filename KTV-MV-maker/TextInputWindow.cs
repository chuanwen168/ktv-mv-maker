using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KTV_MV_maker
{
    /// <summary>
    /// 极简文本输入对话框（WPF 没有内置 InputBox）。
    /// 用途：给样式预设起名字之类的「只需要一行文字」的场合。
    /// </summary>
    public class TextInputWindow : Window
    {
        private TextBox _box;

        /// <summary>用户输入的内容（点「确定」后有效）</summary>
        public string Value { get; private set; }

        public TextInputWindow(Window owner, string title, string prompt, string defaultValue)
        {
            Owner = owner;
            Title = title;
            Width = 460;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x21, 0x26));
            Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xE9, 0xEE));
            FontFamily = new FontFamily("Microsoft YaHei UI,Microsoft YaHei,Segoe UI");
            Value = "";

            StackPanel sp = new StackPanel();
            sp.Margin = new Thickness(18, 16, 18, 14);

            TextBlock tip = new TextBlock();
            tip.Text = prompt;
            tip.FontSize = 12.5;
            tip.TextWrapping = TextWrapping.Wrap;
            tip.Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xCE, 0xD6));
            tip.Margin = new Thickness(0, 0, 0, 8);
            sp.Children.Add(tip);

            _box = new TextBox();
            _box.Text = defaultValue ?? "";
            _box.FontSize = 13.5;
            _box.Padding = new Thickness(6, 4, 6, 4);
            _box.Background = new SolidColorBrush(Color.FromRgb(0x12, 0x15, 0x19));
            _box.Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xE9, 0xEE));
            _box.BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x36));
            _box.CaretBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xB5, 0x3C));
            sp.Children.Add(_box);

            StackPanel btns = new StackPanel();
            btns.Orientation = Orientation.Horizontal;
            btns.HorizontalAlignment = HorizontalAlignment.Right;
            btns.Margin = new Thickness(0, 14, 0, 0);

            Button cancel = MakeButton("取消");
            cancel.Margin = new Thickness(0, 0, 8, 0);
            cancel.Click += delegate { try { DialogResult = false; } catch { Close(); } };
            btns.Children.Add(cancel);

            Button ok = MakeButton("确定");
            ok.IsDefault = true;
            ok.Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xB5, 0x3C));
            ok.Foreground = Brushes.Black;
            ok.Click += delegate { Accept(); };
            btns.Children.Add(ok);

            sp.Children.Add(btns);
            Content = sp;

            Loaded += delegate
            {
                _box.Focus();
                _box.SelectAll();
            };
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter) { Accept(); e.Handled = true; }
                else if (e.Key == Key.Escape) { try { DialogResult = false; } catch { Close(); } }
            };
        }

        private void Accept()
        {
            Value = (_box.Text ?? "").Trim();
            try { DialogResult = true; } catch { Close(); }
        }

        private static Button MakeButton(string text)
        {
            Button b = new Button();
            b.Content = text;
            b.Width = 78;
            b.Height = 28;
            b.BorderThickness = new Thickness(0);
            b.Background = new SolidColorBrush(Color.FromRgb(0x2A, 0x2F, 0x36));
            b.Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xE9, 0xEE));
            b.Cursor = Cursors.Hand;
            return b;
        }
    }
}
