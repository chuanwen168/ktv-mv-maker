using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KTV_MV_maker
{
    /// <summary>
    /// 水印效果放大预览窗（纯代码构建，没有 XAML）。
    /// 主界面水印页的小预览只有 234×132，看不清细节；点它弹出本窗口，
    /// 用接近导出的尺寸显示同一帧画面 + 同一套换算的水印，并且可以在里面直接拖动水印微调。
    /// 关闭方式：Esc、右键、右上角系统关闭按钮。
    /// </summary>
    public class WmPreviewWindow : Window
    {
        /// <summary>放画面和水印的区域（水印坐标相对它计算）</summary>
        public Grid Host { get; private set; }
        /// <summary>底图：抓下来的真实视频帧</summary>
        public Image ImgFrame { get; private set; }
        /// <summary>水印叠加层</summary>
        public Image ImgOverlay { get; private set; }
        /// <summary>没有底图时的提示文字</summary>
        public TextBlock Tip { get; private set; }

        public WmPreviewWindow(Window owner, double width, double height)
        {
            Owner = owner;
            Title = "水印效果预览 · 放大";
            Width = width;
            Height = height;
            MinWidth = 520;
            MinHeight = 320;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.CanResize;
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x13, 0x17));
            Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xE9, 0xEE));
            FontFamily = new FontFamily("Microsoft YaHei UI,Microsoft YaHei,Segoe UI");

            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            TextBlock bar = new TextBlock();
            bar.Text = "水印效果预览（放大）· 可直接拖动水印微调位置 · Esc / 右键关闭";
            bar.FontSize = 12.5;
            bar.Margin = new Thickness(12, 8, 12, 8);
            bar.Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xCE, 0xD6));
            Grid.SetRow(bar, 0);
            root.Children.Add(bar);

            Host = new Grid();
            Host.ClipToBounds = true;
            Host.Background = new SolidColorBrush(Color.FromRgb(0x08, 0x0A, 0x0C));
            Grid.SetRow(Host, 1);

            ImgFrame = new Image();
            ImgFrame.Stretch = Stretch.UniformToFill;
            Host.Children.Add(ImgFrame);

            ImgOverlay = new Image();
            ImgOverlay.Stretch = Stretch.Fill;
            ImgOverlay.Visibility = Visibility.Collapsed;
            ImgOverlay.Cursor = Cursors.SizeAll;
            Host.Children.Add(ImgOverlay);

            Tip = new TextBlock();
            Tip.Text = "先选好视频并抓一帧画面，这里放大显示水印效果";
            Tip.FontSize = 13;
            Tip.TextWrapping = TextWrapping.Wrap;
            Tip.TextAlignment = TextAlignment.Center;
            Tip.HorizontalAlignment = HorizontalAlignment.Center;
            Tip.VerticalAlignment = VerticalAlignment.Center;
            Tip.Margin = new Thickness(20);
            Tip.Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0x93, 0x9E));
            Host.Children.Add(Tip);

            root.Children.Add(Host);
            Content = root;

            KeyDown += new KeyEventHandler(delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) Close();
            });
            MouseRightButtonDown += new MouseButtonEventHandler(delegate(object s, MouseButtonEventArgs e)
            {
                Close();
            });
        }
    }
}
