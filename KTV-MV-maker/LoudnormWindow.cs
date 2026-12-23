using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace KTV_MV_maker
{
    /// <summary>归一化队列里的一条任务</summary>
    public class LoudnormJob
    {
        public string Path;
        private string _status = "等待中";
        public string OutPath = "";

        public LoudnormJob(string path) { Path = path; }

        public string Name { get { return System.IO.Path.GetFileName(Path); } }

        public string Status
        {
            get { return _status; }
            set { _status = value; }
        }

        /// <summary>列表里显示的一行文字（改 Status 后 Items.Refresh 就会跟着变）</summary>
        public string Display { get { return Name + "    [" + _status + "]"; } }
    }

    /// <summary>
    /// 音量归一化：批量把响度拉到统一标准（ffmpeg loudnorm，EBU R128 单遍）。
    /// 完全独立的一个窗口，不参与字幕队列 / 分离队列 / 一键制作队列。
    /// 音频 → .m4a；视频 → 只重编码音轨，画面 -c:v copy。
    /// </summary>
    public class LoudnormWindow : Window
    {
        private readonly List<LoudnormJob> _jobs = new List<LoudnormJob>();
        private readonly string _ffmpeg;

        private ListBox lstJobs;
        private TextBlock txtQueueInfo;
        private TextBlock txtQueueEmpty;
        private TextBlock txtStatus;
        private TextBlock txtSummary;
        private ProgressBar progress;
        private ComboBox cmbLufs;
        private ComboBox cmbTp;
        private ComboBox cmbBitrate;         // 音轨 1（原唱）
        private ComboBox cmbBitrate2;        // 音轨 2（伴奏）
        private CheckBox chkCopyVideo;
        private TextBox txtOutDir;
        private Button btnAdd, btnRemove, btnClear, btnStart, btnStop, btnOutBrowse;

        private volatile bool _running;
        private volatile bool _stopRequested;
        private Process _current;

        // 开始处理时在 UI 线程取好的快照（后台线程不碰控件）
        private string _runOutDir = "";
        private int _runBitrate = 192;
        private int _runBitrate2 = 96;
        private double _runLufs = -16;
        private double _runTp = -1.5;
        private bool _runCopyVideo = true;

        private static readonly string[] AudioExts =
        {
            ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".oga", ".opus", ".wma", ".ape", ".wv",
            ".aif", ".aiff", ".ac3", ".dts", ".amr", ".mka", ".mp2", ".mpga"
        };
        private static readonly string[] VideoExts =
        {
            ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".flv", ".f4v", ".ts", ".m2ts", ".mts",
            ".webm", ".mpg", ".mpeg", ".rmvb", ".rm", ".3gp", ".vob", ".ogv", ".asf", ".m4v"
        };

        public LoudnormWindow(string ffmpegPath)
        {
            _ffmpeg = string.IsNullOrEmpty(ffmpegPath) ? AppPaths.Combine("ffmpeg.exe") : ffmpegPath;

            Title = "音量归一化（批量）";
            Width = 820;
            Height = 640;
            MinWidth = 720;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Microsoft YaHei UI,Microsoft YaHei,Segoe UI");

            // 跟主窗口一致的主题画刷
            ResourceDictionary res = new ResourceDictionary();
            ThemePalette.Fill(res, ThemePalette.LoadPref());
            Background = res["Bg"] as Brush;
            Foreground = res["Text"] as Brush;

            BuildUi(res);
            lstJobs.ItemsSource = _jobs;
            RefreshQueueState();
        }

        private Brush R(ResourceDictionary res, string key)
        {
            return res[key] as Brush;
        }

        private void BuildUi(ResourceDictionary res)
        {
            Grid root = new Grid();
            root.Margin = new Thickness(14, 12, 14, 12);
            for (int i = 0; i < 5; i++)
            {
                RowDefinition rd = new RowDefinition();
                if (i == 3) rd.Height = new GridLength(1, GridUnitType.Star);
                else rd.Height = GridLength.Auto;
                root.RowDefinitions.Add(rd);
            }

            // ---- 第 0 行：说明 ----
            TextBlock desc = new TextBlock();
            desc.Text = "把音量拉齐：不同来源的 MV 响度差得远，批量过一遍，让整批听起来一样大。单遍 EBU R128，只动音量，不动画面。";
            desc.FontSize = 12;
            desc.TextWrapping = TextWrapping.Wrap;
            desc.Foreground = R(res, "TextDim");
            desc.Margin = new Thickness(2, 0, 2, 10);
            Grid.SetRow(desc, 0);
            root.Children.Add(desc);

            // ---- 第 1 行：参数 ----
            Border paramBox = new Border();
            paramBox.Background = R(res, "Panel");
            paramBox.BorderBrush = R(res, "Border");
            paramBox.BorderThickness = new Thickness(1);
            paramBox.CornerRadius = new CornerRadius(8);
            paramBox.Padding = new Thickness(12, 10, 12, 10);
            paramBox.Margin = new Thickness(0, 0, 0, 8);
            Grid.SetRow(paramBox, 1);

            WrapPanel wrap = new WrapPanel();
            wrap.Orientation = Orientation.Horizontal;

            wrap.Children.Add(MakeLabel(res, "目标响度"));
            cmbLufs = MakeCombo(res, 118);
            AddItem(cmbLufs, "-14 LUFS（流媒体偏响）", "-14");
            AddItem(cmbLufs, "-16 LUFS（推荐）", "-16");
            AddItem(cmbLufs, "-18 LUFS（偏轻）", "-18");
            AddItem(cmbLufs, "-20 LUFS（广播偏轻）", "-20");
            AddItem(cmbLufs, "-23 LUFS（广播标准）", "-23");
            cmbLufs.SelectedIndex = 1;
            cmbLufs.ToolTip = "整批的目标响度。-16 LUFS 是 KTV / 网络视频常用的水平；想更响选 -14，想更轻选 -18/-20";
            wrap.Children.Add(cmbLufs);

            wrap.Children.Add(MakeLabel(res, "真峰值上限"));
            cmbTp = MakeCombo(res, 102);
            AddItem(cmbTp, "-1.0 dBTP", "-1");
            AddItem(cmbTp, "-1.5 dBTP（推荐）", "-1.5");
            AddItem(cmbTp, "-2.0 dBTP", "-2");
            cmbTp.SelectedIndex = 1;
            cmbTp.ToolTip = "峰值天花板，留点余量防止后面的 AAC 编码削顶。一般不用改";
            wrap.Children.Add(cmbTp);

            // 双音轨片子的两条音轨码率分开给：轨 1 原唱（人声，给足码率），轨 2 伴奏（可以省一点）
            wrap.Children.Add(MakeLabel(res, "音轨1 码率"));
            cmbBitrate = MakeCombo(res, 108);
            AddItem(cmbBitrate, "128 kbps", "128");
            AddItem(cmbBitrate, "160 kbps", "160");
            AddItem(cmbBitrate, "192 kbps（推荐）", "192");
            AddItem(cmbBitrate, "256 kbps", "256");
            AddItem(cmbBitrate, "320 kbps", "320");
            cmbBitrate.SelectedIndex = 2;
            cmbBitrate.ToolTip = "第 1 条音轨的码率（双音轨片子 = 原唱）。单音轨文件也用它";
            wrap.Children.Add(cmbBitrate);

            wrap.Children.Add(MakeLabel(res, "音轨2 码率"));
            cmbBitrate2 = MakeCombo(res, 108);
            AddItem(cmbBitrate2, "48 kbps", "48");
            AddItem(cmbBitrate2, "64 kbps", "64");
            AddItem(cmbBitrate2, "96 kbps（推荐）", "96");
            AddItem(cmbBitrate2, "128 kbps", "128");
            AddItem(cmbBitrate2, "192 kbps", "192");
            cmbBitrate2.SelectedIndex = 2;
            cmbBitrate2.ToolTip = "第 2 条音轨的码率（双音轨片子 = 伴奏）。只有双音轨文件才用得上，单音轨文件忽略；想两条一样就选同一个数";
            wrap.Children.Add(cmbBitrate2);

            chkCopyVideo = new CheckBox();
            chkCopyVideo.Content = "视频只重编码音轨（画面原样复制）";
            chkCopyVideo.IsChecked = true;
            chkCopyVideo.FontSize = 12;
            chkCopyVideo.VerticalAlignment = VerticalAlignment.Center;
            chkCopyVideo.Margin = new Thickness(6, 2, 6, 2);
            chkCopyVideo.ToolTip = "勾选：视频画面直接复制、只重做音轨，速度快、画质零损失（输出 mp4）。不勾：视频也当音频处理，只导出声音（.m4a）";
            wrap.Children.Add(chkCopyVideo);

            paramBox.Child = wrap;
            root.Children.Add(paramBox);

            // ---- 第 2 行：输出目录 ----
            Grid outRow = new Grid();
            outRow.Margin = new Thickness(0, 0, 0, 8);
            outRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetRow(outRow, 2);

            TextBlock outLbl = new TextBlock();
            outLbl.Text = "输出目录";
            outLbl.FontSize = 12;
            outLbl.Foreground = R(res, "TextDim");
            outLbl.VerticalAlignment = VerticalAlignment.Center;
            outLbl.Margin = new Thickness(2, 0, 8, 0);
            Grid.SetColumn(outLbl, 0);
            outRow.Children.Add(outLbl);

            txtOutDir = new TextBox();
            txtOutDir.FontSize = 12.5;
            txtOutDir.Padding = new Thickness(6, 4, 6, 4);
            txtOutDir.Background = R(res, "Field");
            txtOutDir.Foreground = R(res, "Text");
            txtOutDir.BorderBrush = R(res, "FieldBorder");
            txtOutDir.ToolTip = "留空 = 输出到各自源文件同目录（文件名后加「_归一化」）";
            Grid.SetColumn(txtOutDir, 1);
            outRow.Children.Add(txtOutDir);

            btnOutBrowse = MakeButton(res, "浏览…", 74);
            btnOutBrowse.Margin = new Thickness(8, 0, 0, 0);
            btnOutBrowse.Click += BtnBrowseOut_Click;
            Grid.SetColumn(btnOutBrowse, 2);
            outRow.Children.Add(btnOutBrowse);

            root.Children.Add(outRow);

            // ---- 第 3 行：队列 ----
            Border listBox = new Border();
            listBox.Background = R(res, "Panel");
            listBox.BorderBrush = R(res, "Border");
            listBox.BorderThickness = new Thickness(1);
            listBox.CornerRadius = new CornerRadius(8);
            listBox.Padding = new Thickness(8, 8, 8, 8);
            Grid.SetRow(listBox, 3);

            Grid lg = new Grid();
            lg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            lg.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Grid head = new Grid();
            head.Margin = new Thickness(2, 0, 2, 6);
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            txtQueueInfo = new TextBlock();
            txtQueueInfo.Text = "队列为空";
            txtQueueInfo.FontSize = 12;
            txtQueueInfo.Foreground = R(res, "TextDim");
            txtQueueInfo.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(txtQueueInfo, 0);
            head.Children.Add(txtQueueInfo);

            StackPanel btns = new StackPanel();
            btns.Orientation = Orientation.Horizontal;
            Grid.SetColumn(btns, 1);

            btnAdd = MakeButton(res, "添加文件…", 92);
            btnAdd.Margin = new Thickness(0, 0, 6, 0);
            btnAdd.Click += BtnAdd_Click;
            btns.Children.Add(btnAdd);

            btnRemove = MakeButton(res, "移除", 60);
            btnRemove.Margin = new Thickness(0, 0, 6, 0);
            btnRemove.Click += BtnRemove_Click;
            btns.Children.Add(btnRemove);

            btnClear = MakeButton(res, "清空", 60);
            btnClear.Click += BtnClear_Click;
            btns.Children.Add(btnClear);

            head.Children.Add(btns);
            Grid.SetRow(head, 0);
            lg.Children.Add(head);

            Grid listHost = new Grid();
            Grid.SetRow(listHost, 1);

            lstJobs = new ListBox();
            lstJobs.Background = Brushes.Transparent;
            lstJobs.BorderThickness = new Thickness(0);
            lstJobs.Foreground = R(res, "Text");
            lstJobs.SelectionMode = SelectionMode.Extended;
            lstJobs.AllowDrop = true;
            lstJobs.DragOver += Jobs_DragOver;
            lstJobs.Drop += Jobs_Drop;

            DataTemplate tpl = new DataTemplate();
            FrameworkElementFactory fef = new FrameworkElementFactory(typeof(TextBlock));
            fef.SetBinding(TextBlock.TextProperty, new Binding("Display"));
            fef.SetValue(TextBlock.FontSizeProperty, 12.5);
            fef.SetValue(TextBlock.MarginProperty, new Thickness(4, 3, 4, 3));
            fef.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            tpl.VisualTree = fef;
            lstJobs.ItemTemplate = tpl;
            listHost.Children.Add(lstJobs);

            txtQueueEmpty = new TextBlock();
            txtQueueEmpty.Text = "把音频 / 视频拖到这里，或点「添加文件…」\n（支持 mp3、flac、wav、m4a、aac、ogg …，视频可拖 mp4、mkv、mov、avi 等）";
            txtQueueEmpty.FontSize = 12;
            txtQueueEmpty.TextAlignment = TextAlignment.Center;
            txtQueueEmpty.Foreground = R(res, "TextMuted");
            txtQueueEmpty.HorizontalAlignment = HorizontalAlignment.Center;
            txtQueueEmpty.VerticalAlignment = VerticalAlignment.Center;
            txtQueueEmpty.IsHitTestVisible = false;
            listHost.Children.Add(txtQueueEmpty);

            lg.Children.Add(listHost);
            listBox.Child = lg;
            root.Children.Add(listBox);

            // ---- 第 4 行：进度 + 底部按钮 ----
            StackPanel bottom = new StackPanel();
            bottom.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(bottom, 4);

            progress = new ProgressBar();
            progress.Minimum = 0;
            progress.Maximum = 100;
            progress.Height = 6;
            progress.Margin = new Thickness(2, 0, 2, 8);
            progress.Foreground = R(res, "Accent");
            progress.Background = R(res, "Track");
            progress.BorderThickness = new Thickness(0);
            bottom.Children.Add(progress);

            Grid foot = new Grid();
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel texts = new StackPanel();
            txtStatus = new TextBlock();
            txtStatus.Text = "待开始";
            txtStatus.FontSize = 12.5;
            txtStatus.TextTrimming = TextTrimming.CharacterEllipsis;
            txtStatus.Foreground = R(res, "Text");
            texts.Children.Add(txtStatus);

            txtSummary = new TextBlock();
            txtSummary.Text = "";
            txtSummary.FontSize = 11.5;
            txtSummary.Margin = new Thickness(0, 3, 0, 0);
            txtSummary.Foreground = R(res, "TextDim");
            texts.Children.Add(txtSummary);

            Grid.SetColumn(texts, 0);
            foot.Children.Add(texts);

            StackPanel runBtns = new StackPanel();
            runBtns.Orientation = Orientation.Horizontal;
            runBtns.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(runBtns, 1);

            btnStart = MakeButton(res, "开始处理", 96);
            btnStart.Margin = new Thickness(0, 0, 8, 0);
            btnStart.Background = R(res, "Accent");
            btnStart.Foreground = R(res, "AccentText");
            btnStart.Click += BtnStart_Click;
            runBtns.Children.Add(btnStart);

            btnStop = MakeButton(res, "停止", 74);
            btnStop.Margin = new Thickness(0, 0, 8, 0);
            btnStop.IsEnabled = false;
            btnStop.Click += BtnStop_Click;
            runBtns.Children.Add(btnStop);

            Button btnClose = MakeButton(res, "关闭", 74);
            btnClose.Click += delegate { Close(); };
            runBtns.Children.Add(btnClose);

            foot.Children.Add(runBtns);
            bottom.Children.Add(foot);

            root.Children.Add(bottom);
            Content = root;
        }

        // ---------------- 小控件工厂 ----------------

        private static TextBlock MakeLabel(ResourceDictionary res, string text)
        {
            TextBlock t = new TextBlock();
            t.Text = text;
            t.FontSize = 12;
            t.VerticalAlignment = VerticalAlignment.Center;
            t.Margin = new Thickness(0, 2, 6, 2);
            t.Foreground = res["TextDim"] as Brush;
            return t;
        }

        private static ComboBox MakeCombo(ResourceDictionary res, double width)
        {
            ComboBox c = new ComboBox();
            c.Width = width;
            c.Height = 26;
            c.FontSize = 12;
            c.VerticalAlignment = VerticalAlignment.Center;
            c.Margin = new Thickness(0, 2, 16, 2);
            return c;
        }

        private static void AddItem(ComboBox c, string text, string tag)
        {
            ComboBoxItem it = new ComboBoxItem();
            it.Content = text;
            it.Tag = tag;
            it.FontSize = 12;
            c.Items.Add(it);
        }

        private static Button MakeButton(ResourceDictionary res, string text, double width)
        {
            Button b = new Button();
            b.Content = text;
            b.Width = width;
            b.Height = 26;
            b.FontSize = 12;
            b.BorderThickness = new Thickness(0);
            b.Cursor = Cursors.Hand;
            b.Background = res["BtnBg"] as Brush;
            b.Foreground = res["Text"] as Brush;
            return b;
        }

        // ---------------- 队列维护 ----------------

        private bool IsSupported(string path)
        {
            string ext = System.IO.Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return false;
            ext = ext.ToLowerInvariant();
            for (int i = 0; i < AudioExts.Length; i++) if (AudioExts[i] == ext) return true;
            for (int i = 0; i < VideoExts.Length; i++) if (VideoExts[i] == ext) return true;
            return false;
        }

        private static bool IsVideoFile(string path)
        {
            string ext = System.IO.Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return false;
            ext = ext.ToLowerInvariant();
            for (int i = 0; i < VideoExts.Length; i++) if (VideoExts[i] == ext) return true;
            return false;
        }

        private void AddPath(string path)
        {
            if (!File.Exists(path) || !IsSupported(path)) return;
            for (int i = 0; i < _jobs.Count; i++)
                if (string.Equals(_jobs[i].Path, path, StringComparison.OrdinalIgnoreCase)) return;
            _jobs.Add(new LoudnormJob(path));
        }

        private void AddPaths(string[] paths)
        {
            int before = _jobs.Count;
            for (int i = 0; i < paths.Length; i++)
            {
                if (Directory.Exists(paths[i]))
                {
                    foreach (string f in Directory.GetFiles(paths[i]))
                        if (IsSupported(f)) AddPath(f);
                }
                else AddPath(paths[i]);
            }
            lstJobs.Items.Refresh();
            RefreshQueueState();
            int added = _jobs.Count - before;
            txtStatus.Text = added > 0 ? ("已加入 " + added + " 个文件") : "没有可用的文件";
        }

        private void RefreshQueueState()
        {
            bool empty = _jobs.Count == 0;
            if (txtQueueEmpty != null) txtQueueEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            if (txtQueueInfo != null) txtQueueInfo.Text = empty ? "队列为空，拖入或点「添加文件…」" : ("队列 " + _jobs.Count + " 个文件");
            if (btnRemove != null) btnRemove.IsEnabled = !empty && !_running;
            if (btnClear != null) btnClear.IsEnabled = !empty && !_running;
            if (btnStart != null) btnStart.IsEnabled = !empty && !_running;
            if (btnAdd != null) btnAdd.IsEnabled = !_running;
        }

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "选择要归一化音量的音频 / 视频（可多选）";
            dlg.Filter = "音频 / 视频 (*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.wma;*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.flv;*.ts;*.webm)"
                       + "|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.wma;*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.flv;*.ts;*.webm"
                       + "|音频文件 (*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.wma)|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.wma"
                       + "|视频文件 (*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.flv;*.ts;*.webm)|*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.flv;*.ts;*.webm"
                       + "|所有文件 (*.*)|*.*";
            dlg.Multiselect = true;
            if (dlg.ShowDialog(this) == true) AddPaths(dlg.FileNames);
        }

        private void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            if (_running) { MessageBox.Show(this, "处理进行中，先点「停止」再改队列。", "提示"); return; }
            for (int i = lstJobs.SelectedItems.Count - 1; i >= 0; i--)
                _jobs.Remove((LoudnormJob)lstJobs.SelectedItems[i]);
            lstJobs.Items.Refresh();
            RefreshQueueState();
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            if (_running) { MessageBox.Show(this, "处理进行中，先点「停止」再清空。", "提示"); return; }
            _jobs.Clear();
            progress.Value = 0;
            txtStatus.Text = "队列已清空";
            txtSummary.Text = "";
            lstJobs.Items.Refresh();
            RefreshQueueState();
        }

        private void Jobs_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Jobs_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            AddPaths((string[])e.Data.GetData(DataFormats.FileDrop));
        }

        private void BtnBrowseOut_Click(object sender, RoutedEventArgs e)
        {
            System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog();
            dlg.Description = "选择归一化输出目录（留空则与源文件同目录）";
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) txtOutDir.Text = dlg.SelectedPath;
        }

        // ---------------- 参数 ----------------

        private static double TagDouble(ComboBox c, double def)
        {
            ComboBoxItem it = c == null ? null : c.SelectedItem as ComboBoxItem;
            if (it == null || it.Tag == null) return def;
            double v;
            if (!double.TryParse(it.Tag.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return def;
            return v;
        }

        private static int TagInt(ComboBox c, int def)
        {
            ComboBoxItem it = c == null ? null : c.SelectedItem as ComboBoxItem;
            if (it == null || it.Tag == null) return def;
            int v;
            if (!int.TryParse(it.Tag.ToString(), out v)) return def;
            return v;
        }

        private string UniqueOut(string dir, string baseName, string ext)
        {
            string p = System.IO.Path.Combine(dir, baseName + ".m4a");
            if (ext == ".mp4") p = System.IO.Path.Combine(dir, baseName + ".mp4");
            if (!File.Exists(p)) return p;
            for (int i = 1; i < 1000; i++)
            {
                p = ext == ".mp4"
                    ? System.IO.Path.Combine(dir, baseName + "(" + i + ").mp4")
                    : System.IO.Path.Combine(dir, baseName + "(" + i + ").m4a");
                if (!File.Exists(p)) return p;
            }
            return System.IO.Path.Combine(dir, baseName + "_" + DateTime.Now.Ticks + ext);
        }

        // ---------------- 执行 ----------------

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_running)
            {
                if (MessageBox.Show(this, "处理还在进行，关闭会中断当前文件。确定关闭？", "确认",
                                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                {
                    e.Cancel = true;
                    return;
                }
                _stopRequested = true;
                KillCurrent();
            }
            base.OnClosing(e);
        }

        private void KillCurrent()
        {
            try { if (_current != null && !_current.HasExited) _current.Kill(); } catch { }
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_running) return;
            if (!File.Exists(_ffmpeg))
            {
                MessageBox.Show(this, "未找到 ffmpeg：" + _ffmpeg + "\n请把 ffmpeg.exe 放到程序目录（与 exe 同目录）。",
                    "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (_jobs.Count == 0) return;

            string dir = txtOutDir.Text == null ? "" : txtOutDir.Text.Trim();
            if (dir.Length > 0 && !Directory.Exists(dir))
            {
                MessageBox.Show(this, "输出目录不存在：" + dir, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            for (int i = 0; i < _jobs.Count; i++) _jobs[i].Status = "等待中";

            _stopRequested = false;
            _running = true;
            _runOutDir = dir;
            _runLufs = TagDouble(cmbLufs, -16);
            _runTp = TagDouble(cmbTp, -1.5);
            _runBitrate = TagInt(cmbBitrate, 192);
            _runBitrate2 = TagInt(cmbBitrate2, 96);
            _runCopyVideo = chkCopyVideo.IsChecked == true;

            btnStart.IsEnabled = false;
            btnStop.IsEnabled = true;
            btnAdd.IsEnabled = false;
            btnRemove.IsEnabled = false;
            btnClear.IsEnabled = false;
            progress.Value = 0;
            txtSummary.Text = "";
            txtStatus.Text = "准备开始…";

            Thread th = new Thread(delegate() { RunQueue(); });
            th.IsBackground = true;
            th.Start();
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            _stopRequested = true;
            btnStop.IsEnabled = false;
            txtStatus.Text = "正在停止（等当前文件退出）…";
            KillCurrent();
        }

        private void RunQueue()
        {
            int total = _jobs.Count;
            int ok = 0, fail = 0, stopped = 0;

            for (int i = 0; i < _jobs.Count; i++)
            {
                LoudnormJob job = _jobs[i];
                if (_stopRequested)
                {
                    job.Status = "已停止";
                    stopped++;
                    continue;
                }

                job.Status = "处理中…";
                SetStatusText("(" + (i + 1) + "/" + total + ") 正在处理：" + job.Name);
                SetProgress(i * 100 / total);
                RefreshList();

                string err;
                int audioCount = ProbeAudioCount(job.Path);
                if (audioCount == 0)
                {
                    job.Status = "失败";
                    fail++;
                    SetStatusText("失败：" + job.Name + " — 没有音频轨道");
                    RefreshList();
                    SetProgress((i + 1) * 100 / total);
                    continue;
                }
                int tracks = audioCount >= 2 ? 2 : 1;
                if (tracks == 2)
                    SetStatusText("(" + (i + 1) + "/" + total + ") 正在处理（双音轨：" +
                                  _runBitrate + "k / " + _runBitrate2 + "k）：" + job.Name);

                bool asVideo = _runCopyVideo && IsVideoFile(job.Path);
                string ext = asVideo ? ".mp4" : ".m4a";
                string dir = _runOutDir;
                if (dir.Length == 0) dir = System.IO.Path.GetDirectoryName(job.Path);
                string outPath = UniqueOut(dir, System.IO.Path.GetFileNameWithoutExtension(job.Path) + "_归一化", ext);
                job.OutPath = outPath;

                bool success = NormalizeOne(job.Path, outPath, asVideo, tracks, i + 1, total, out err);

                if (_stopRequested)
                {
                    job.Status = "已停止";
                    if (File.Exists(outPath)) { try { File.Delete(outPath); } catch { } }
                    job.OutPath = "";
                    stopped++;
                }
                else if (success && File.Exists(outPath))
                {
                    job.Status = "完成";
                    ok++;
                }
                else
                {
                    job.Status = "失败";
                    if (File.Exists(outPath)) { try { File.Delete(outPath); } catch { } }
                    job.OutPath = "";
                    fail++;
                    if (!string.IsNullOrEmpty(err)) SetStatusText("失败：" + job.Name + " — " + Shorten(err, 160));
                }
                RefreshList();
                SetProgress((i + 1) * 100 / total);
            }

            Finish(ok, fail, stopped);
        }

        /// <summary>调 ffmpeg 做单个文件的响度归一化（单遍 loudnorm；tracks=2 时两条音轨各跑一路）</summary>
        private bool NormalizeOne(string src, string dst, bool asVideo, int tracks, int fileIndex, int fileTotal, out string err)
        {
            err = "";
            try
            {
                double durMs = ProbeDurationMs(src);

                string loud = string.Format(CultureInfo.InvariantCulture, "loudnorm=I={0}:TP={1}:LRA=11", _runLufs, _runTp);
                System.Text.StringBuilder args = new System.Text.StringBuilder();
                args.Append("-y -hide_banner -nostats -loglevel error -progress pipe:1 -i \"").Append(src).Append("\" ");

                if (asVideo) args.Append("-map 0:v:0 -c:v copy ");

                if (tracks == 1)
                {
                    args.Append("-map 0:a:0 -af ").Append(loud)
                        .Append(" -c:a aac -b:a ").Append(_runBitrate).Append("k");
                }
                else
                {
                    args.Append("-filter_complex \"[0:a:0]").Append(loud).Append("[a0];[0:a:1]").Append(loud).Append("[a1]\" ")
                        .Append("-map \"[a0]\" -map \"[a1]\" ")
                        .Append("-c:a:0 aac -b:a:0 ").Append(_runBitrate).Append("k ")
                        .Append("-c:a:1 aac -b:a:1 ").Append(_runBitrate2).Append("k ")
                        .Append("-metadata:s:a:0 title=\"原唱\" -metadata:s:a:0 handler_name=\"原唱\" -metadata:s:a:0 language=chi -disposition:a:0 default ")
                        .Append("-metadata:s:a:1 title=\"伴奏\" -metadata:s:a:1 handler_name=\"伴奏\" -metadata:s:a:1 language=chi -disposition:a:1 0 ");
                }

                if (!asVideo) args.Append("-vn ");
                args.Append("-movflags +faststart \"").Append(dst).Append("\"");

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = _ffmpeg;
                psi.Arguments = args.ToString();
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardOutput = true;

                Process p = new Process();
                p.StartInfo = psi;

                System.Text.StringBuilder errSb = new System.Text.StringBuilder();
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null && errSb.Length < 4000) errSb.AppendLine(e.Data);
                };

                p.Start();
                _current = p;
                p.BeginErrorReadLine();

                double lastFrac = -1;
                try
                {
                    string line;
                    while ((line = p.StandardOutput.ReadLine()) != null)
                    {
                        if (_stopRequested) break;
                        if (!line.StartsWith("out_time_ms=")) continue;
                        double us;
                        if (!double.TryParse(line.Substring(12), NumberStyles.Float, CultureInfo.InvariantCulture, out us)) continue;
                        double frac = durMs > 0 ? (us / 1000.0) / durMs : 0;
                        if (frac < 0) frac = 0;
                        if (frac > 1) frac = 1;
                        if (frac - lastFrac < 0.005) continue;
                        lastFrac = frac;
                        int pct = (int)(((fileIndex - 1) + frac) * 100.0 / fileTotal);
                        SetProgress(pct);
                        SetStatusText("(" + fileIndex + "/" + fileTotal + ") 正在处理：" +
                                      System.IO.Path.GetFileName(src) + " — " + (int)(frac * 100) + "%");
                    }
                }
                catch { }

                p.WaitForExit();
                _current = null;
                int code = p.ExitCode;
                try { p.Dispose(); } catch { }

                if (_stopRequested) { err = ""; return false; }
                if (code != 0) { err = errSb.ToString(); return false; }
                return true;
            }
            catch (Exception ex)
            {
                _current = null;
                err = ex.Message;
                return false;
            }
        }

        private string FfprobePath()
        {
            string d = System.IO.Path.GetDirectoryName(_ffmpeg);
            return string.IsNullOrEmpty(d) ? "ffprobe.exe" : System.IO.Path.Combine(d, "ffprobe.exe");
        }

        /// <summary>ffprobe 数音频流条数（0 = 确实没有音轨；探测不到工具时按 1 条处理，交给 ffmpeg 自己报错）</summary>
        private int ProbeAudioCount(string src)
        {
            try
            {
                string probe = FfprobePath();
                if (!File.Exists(probe)) return 1;
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = probe;
                psi.Arguments = "-v error -select_streams a -show_entries stream=index -of csv=p=0 \"" + src + "\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                Process p = new Process();
                p.StartInfo = psi;
                p.Start();
                string s = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                int n = 0;
                string[] lines = s.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++) if (lines[i].Trim().Length > 0) n++;
                return n;
            }
            catch { return 1; }
        }

        private double ProbeDurationMs(string src)
        {
            try
            {
                string probe = FfprobePath();
                if (!File.Exists(probe)) return 0;
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = probe;
                psi.Arguments = "-v error -show_entries format=duration -of csv=p=0 \"" + src + "\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                Process p = new Process();
                p.StartInfo = psi;
                p.Start();
                string s = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                double sec;
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out sec))
                    return sec * 1000.0;
            }
            catch { }
            return 0;
        }

        private static string Shorten(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("\r", " ").Replace("\n", " ");
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            if (s.Length <= max) return s.Trim();
            return s.Substring(0, max).Trim() + "…";
        }

        // ---------------- UI 线程更新 ----------------

        private void RefreshList()
        {
            Dispatcher.BeginInvoke(new Action(delegate() { lstJobs.Items.Refresh(); }));
        }

        private void SetStatusText(string text)
        {
            Dispatcher.BeginInvoke(new Action(delegate() { txtStatus.Text = text; }));
        }

        private void SetProgress(int percent)
        {
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;
            Dispatcher.BeginInvoke(new Action(delegate() { progress.Value = percent; }));
        }

        private void Finish(int ok, int fail, int stopped)
        {
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                _running = false;
                btnStop.IsEnabled = false;
                RefreshQueueState();
                if (!_stopRequested) progress.Value = 100;
                txtStatus.Text = _stopRequested
                    ? ("已停止（完成 " + ok + "，失败 " + fail + "，未处理 " + stopped + "）")
                    : ("处理结束：完成 " + ok + "，失败 " + fail);
                txtSummary.Text = string.Format(CultureInfo.InvariantCulture,
                    "目标 {0} LUFS · 峰值 {1} dBTP · 音轨1（原唱）{2} kbps / 音轨2（伴奏）{3} kbps · {4}",
                    _runLufs, _runTp, _runBitrate, _runBitrate2,
                    _runCopyVideo ? "视频只重编码音轨（输出 mp4）" : "只导出音频（输出 m4a）");
                lstJobs.Items.Refresh();
            }));
        }
    }
}
