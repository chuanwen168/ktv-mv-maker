using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace KTV_MV_maker
{
    /// <summary>
    /// 主窗口：选择视频与 KRC 歌词 → 预览双排歌词 → 调用 ffmpeg 合成带卡拉OK字幕的 MV。
    /// 预览：LibVLC 内嵌播放（自带解码器，全格式，进度条/歌词同步）；
    /// 备用：ffplay 外部预览（独立窗口）。
    /// </summary>
    public partial class Window1 : Window
    {
        private KrcLyrics _lyrics;              // 已解析的歌词
        private DispatcherTimer _timer;         // 预览刷新定时器
        private bool _seeking;                  // 用户正在拖动进度条
        private bool _exporting;                // 正在合成
        private Process _ffplayProcess;         // ffplay 外部预览进程（独立窗口）
        private VlcPlayer _vlc = new VlcPlayer();// LibVLC 内嵌播放器（全格式解码）
        private MvExporter _exporter = new MvExporter();
        // 字体下拉（fonts 目录扫描结果）与当前选中字体
        private System.Collections.Generic.List<FontEntry> _fontEntries;
        private FontEntry _selectedFont;
        /// <summary>本地字体（Windows 已安装）选中的那一个；与 _selectedFont 互斥</summary>
        private FontEntry _selectedLocalFont;
        /// <summary>程序在里面改下拉框选中项时置 true，避免 SelectionChanged 互相打架</summary>
        private bool _fontSync;
        private bool _localFontsLoaded;
        /// <summary>片头歌名单独使用的字体；null 或族名为空 = 跟随正文字体</summary>
        private FontEntry _titleFont;
        /// <summary>程序在同步「歌名字体」下拉时置 true，避免 SelectionChanged 递归</summary>
        private bool _titleFontSync;
        /// <summary>「歌名字体」下拉里是否已经并入本机已装字体（第一次展开时才去读注册表）</summary>
        private bool _titleFontSystemLoaded;
        // 水印效果预览：真实视频帧 + 按参数叠加的水印
        private double _wmImageAspect;          // 水印图片 高/宽
        private int _wmFrameSeq;                // 抓帧请求序号（只认最新一次）
        private string _wmImagePath;            // 当前水印图片路径（避免重复解码）
        private string _wmFramePath;            // 当前预览底图文件
        private int _wmOutWidth;                // 导出画面宽度（水印边距换算用）
        private int _wmXPercent = 100;          // 自由位置：横向百分比（0 左 / 100 右）
        private int _wmYPercent = 100;          // 自由位置：纵向百分比（0 上 / 100 下）
        private bool _wmXYTouched;              // 用户是否手动调过 X / Y（决定勾「自由位置」时是否沿用九宫格）
        private bool _wmDragging;               // 是否正在拖动水印
        private Point _wmGrabOffset;            // 拖动起点相对水印左上角的偏移
        private WmPreviewWindow _wmBig;         // 水印放大预览窗（点小预览弹出）
        private bool _wmBigDragging;            // 是否正在放大窗里拖动水印
        private Point _wmBigGrab;               // 放大窗拖动起点偏移

        // 歌词自定义样式（默认：未唱白色、已唱金色）
        private System.Drawing.Color _textColor = System.Drawing.Color.White;
        private System.Drawing.Color _karaokeColor = System.Drawing.Color.FromArgb(0xFF, 0xB8, 0x00);
        // 开唱倒计时图案颜色（默认青蓝，独立于未唱/已唱色）
        private System.Drawing.Color _countdownColor = System.Drawing.Color.FromArgb(0x00, 0xA8, 0xFF);
        // 开场标题/词曲信息行颜色（默认洋红，独立于正文歌词）
        private System.Drawing.Color _titleColor = System.Drawing.Color.FromArgb(0xFF, 0x00, 0xFF);
        /// <summary>歌词列表焦点由程序同步时置 true，避免触发"点击跳转"</summary>
        private bool _lyricListSync;
        /// <summary>正在加载视频预览（防止连续点击重复创建播放器导致卡死）</summary>
        private bool _playBusy;
        /// <summary>空格键节流用（Stopwatch 不会像 TickCount 那样溢出）</summary>
        private readonly Stopwatch _spaceWatch = Stopwatch.StartNew();
        /// <summary>上次空格切换时的毫秒数；-1000 保证第一次一定能触发</summary>
        private long _lastSpaceToggleMs = -1000;
        // 视频探测结果缓存（ffprobe 每次都启动进程，连续点播放会卡死界面，这里只探一次）
        private string _probePath;
        private int _probeW, _probeH;
        private double _probeDur;

        // 标记第一句开唱：换字幕需要重启播放器，重启后要跳回的位置（-1 表示无需跳回）
        private long _pendingSeekMs = -1;
        private bool _pendingSeekPause;
        private int _pendingSeekStage;
        // 预览字幕文件序号：每次用新文件名，避免覆盖 libvlc/libass 可能仍占用的旧文件
        private int _assSeq;
        private string _lastPreviewAssPath;

        // ---------------- 深色 / 浅色主题 ----------------
        private bool _lightTheme;
        /// <summary>音频转码窗口（非模态，跟着主窗口走）</summary>
        private AudioConvertWindow _audioWin;
        /// <summary>伴奏分离窗口（非模态）</summary>
        private SeparateWindow _sepWin;
        private MixTrackWindow _mixWin;
        private LoudnormWindow _loudWin;          // 音量归一化窗口（独立功能，不进队列）
        /// <summary>一键制作窗口（非模态）</summary>

        private TaskQueueWindow _queueWin;        // 字幕队列窗口
        private TaskQueueWindow _oneClickQueueWin; // 一键制作队列窗口
        private TaskQueueWindow _sepQueueWin;      // 伴奏分离队列窗口

        /// <summary>
        /// 整套换色：色板集中在 ThemePalette（主窗/批量窗/音频转码窗共用），
        /// 界面所有颜色都是 DynamicResource 引用，替换资源后立即生效，不重建窗口、不打断播放。
        /// </summary>
        private void ApplyTheme(bool light)
        {
            _lightTheme = light;
            ThemePalette.Fill(Resources, light);

            Background = (Brush)Resources["Bg"];
            Foreground = (Brush)Resources["Text"];

            if (btnTheme != null)
            {
                btnTheme.Content = light ? "深色" : "浅色";
                btnTheme.ToolTip = light ? "当前浅色，点击切回深色" : "当前深色，点击切到浅色";
            }
        }

        private void BtnTheme_Click(object sender, RoutedEventArgs e)
        {
            ApplyTheme(!_lightTheme);
            ThemePalette.SavePref(_lightTheme);
            txtLog.Text = _lightTheme ? "已切换到浅色主题" : "已切换到深色主题";
        }

        /// <summary>顶栏窄的时候逐级收缩品牌区，给右侧按钮让位置（按钮文字不允许被裁）</summary>
        private void UpdateHeaderBrand()
        {
            if (panelBrand == null) return;
            double w = ActualWidth > 0 ? ActualWidth : Width;
            if (txtBrandSub != null) txtBrandSub.Visibility = w >= 1210 ? Visibility.Visible : Visibility.Collapsed;
            if (bdVersion != null) bdVersion.Visibility = w >= 1090 ? Visibility.Visible : Visibility.Collapsed;
            panelBrand.Visibility = w >= 1010 ? Visibility.Visible : Visibility.Collapsed;
        }

        public Window1()
        {
            InitializeComponent();
            ApplyTheme(ThemePalette.LoadPref());   // 启动时恢复上次的深/浅主题

            // 屏幕比默认窗口小时自动收一收，别让顶栏右侧那排按钮跑到屏幕外面去
            try
            {
                System.Windows.Rect wa = SystemParameters.WorkArea;
                if (Width > wa.Width - 16) Width = Math.Max(MinWidth, wa.Width - 16);
                if (Height > wa.Height - 16) Height = Math.Max(MinHeight, wa.Height - 16);
            }
            catch { }

            // 顶栏窄了先收标题（副标题 → 版本号 → 整块），保证右边那排按钮一个字都不缺
            this.SizeChanged += delegate { UpdateHeaderBrand(); };
            UpdateHeaderBrand();

            _timer = new DispatcherTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(80);
            _timer.Tick += Timer_Tick;
            _timer.Start();

            slider.Minimum = 0;
            slider.Maximum = 1000;
            slider.Value = 0;

            // 绿色便携：ffmpeg 默认取程序目录
            txtFfmpeg.Text = AppPaths.Combine("ffmpeg.exe");

            // 任务队列按钮上的计数器跟随队列变化
            TaskQueueService.Changed += QueueChanged;
            UpdateQueueBadge();

            // 播放器异步重建：真正开播后再刷新状态文字（旧播放器要先完全释放，UI 不会卡住）
            _vlc.Started += Vlc_Started;

            CleanupPreviewAss();   // 清掉上次运行留下的预览字幕（每次预览都会按序号重新生成）

            if (!VlcPlayer.IsAvailable())
            {
                txtStatus.Text = "提示：未找到播放库（程序目录 libvlc\\，LibVLC），播放预览不可用（合成不受影响）。";
            }

            // 初始化歌词样式按钮显示
            UpdateColorButton(btnTextColor, _textColor, "未唱");
            UpdateColorButton(btnKaraokeColor, _karaokeColor, "已唱");
            UpdateColorButton(btnCountdownColor, _countdownColor, "倒计时");
            UpdateColorButton(btnTitleColor, _titleColor, "歌名");
            UpdateEffectHint();
            ChkInfo_CheckedChanged(null, null);   // 片头信息开关初始状态（关闭时标题颜色按钮禁用）
            LoadFonts();                          // 字体下拉：fonts 目录里有几个列几个
            // 样式预设：扫 presets 目录，并把上次用的那套套上（没有就保持默认样式）
            ReloadPresets(AppPrefs.Get("style.preset", ""));
            if (SelectedPreset() != null) ApplyPreset(SelectedPreset());
            ChkWatermark_Checked(null, null);
            ChkSoftSub_Checked(null, null);
        }

        /// <summary>清理临时目录里的预览字幕文件（preview_*.ass，退出/启动时顺手删，失败无所谓）</summary>
        private void CleanupPreviewAss()
        {
            try
            {
                string dir = _exporter.TempDir;
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (string f in Directory.GetFiles(dir, "preview_*.ass"))
                {
                    try { File.Delete(f); } catch { }
                }
                foreach (string f in Directory.GetFiles(dir, "wm_frame_*.jpg"))
                {
                    try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }

        // ---------------- 字体 / 输出画面 / 水印 / 批量 ----------------

        /// <summary>扫描 fonts 目录并填充字体下拉框（保留上次选择）</summary>
        private void LoadFonts()
        {
            if (cmbFont == null) return;
            string keep = _selectedFont == null ? null : _selectedFont.FilePath;
            _fontEntries = FontCatalog.Scan(AppPaths.Combine("fonts"));
            // 扫到的字体文件私有加载进本进程：预览（libvlc/libass）就能直接用，不需要装到本机
            for (int i = 0; i < _fontEntries.Count; i++)
            {
                if (!string.IsNullOrEmpty(_fontEntries[i].FilePath))
                    FontPrivateLoad.EnsureLoaded(_fontEntries[i].FilePath);
            }
            cmbFont.Items.Clear();
            int sel = 0;
            for (int i = 0; i < _fontEntries.Count; i++)
            {
                FontEntry e = _fontEntries[i];
                cmbFont.Items.Add(e);
                if (keep != null && string.Equals(e.FilePath, keep, StringComparison.OrdinalIgnoreCase)) sel = i;
            }
            if (cmbFont.Items.Count > 0)
            {
                _fontSync = true;
                try { cmbFont.SelectedIndex = sel; } finally { _fontSync = false; }
                _selectedFont = _fontEntries[sel];
            }
            else
            {
                _selectedFont = null;
            }

            LoadTitleFonts(false);   // 「歌名字体」下拉跟随同一批字体（本机字体等展开时再补）
        }

        /// <summary>
        /// 填充「歌名字体」下拉：第一项固定为「跟随正文字体」，其后是 fonts 目录字体，
        /// withSystem=true 时再并入本机已装字体（读注册表，只在第一次展开下拉时做）。
        /// </summary>
        private void LoadTitleFonts(bool withSystem)
        {
            if (cmbTitleFont == null) return;
            string keep = (_titleFont == null || string.IsNullOrEmpty(_titleFont.FamilyName))
                ? "" : _titleFont.FamilyName;

            _titleFontSync = true;
            try
            {
                cmbTitleFont.Items.Clear();
                cmbTitleFont.Items.Add(new FontEntry { Display = "跟随正文字体", FamilyName = "", FilePath = "" });

                int sel = 0;
                System.Collections.Generic.List<FontEntry> dir = FontCatalog.Scan(AppPaths.Combine("fonts"));
                for (int i = 0; i < dir.Count; i++)
                {
                    cmbTitleFont.Items.Add(dir[i]);
                    if (keep.Length > 0 && string.Equals(dir[i].FamilyName, keep, StringComparison.OrdinalIgnoreCase))
                        sel = cmbTitleFont.Items.Count - 1;
                }
                if (withSystem)
                {
                    System.Collections.Generic.List<FontEntry> sys = FontCatalog.ScanSystem();
                    for (int i = 0; i < sys.Count; i++)
                    {
                        FontEntry e = new FontEntry();
                        e.FamilyName = sys[i].FamilyName;
                        e.FilePath = sys[i].FilePath;
                        e.IsSystem = true;
                        e.Display = "本机 · " + sys[i].Display;
                        cmbTitleFont.Items.Add(e);
                        if (keep.Length > 0 && string.Equals(e.FamilyName, keep, StringComparison.OrdinalIgnoreCase))
                            sel = cmbTitleFont.Items.Count - 1;
                    }
                }
                cmbTitleFont.SelectedIndex = sel;
            }
            finally { _titleFontSync = false; }

            _titleFont = cmbTitleFont.SelectedItem as FontEntry;
            if (_titleFont != null && string.IsNullOrEmpty(_titleFont.FamilyName)) _titleFont = null;
        }

        /// <summary>第一次展开「歌名字体」时把本机已装字体并进来（读注册表，避免启动变慢）</summary>
        private void CmbTitleFont_DropDownOpened(object sender, EventArgs e)
        {
            if (_titleFontSystemLoaded) return;
            _titleFontSystemLoaded = true;
            LoadTitleFonts(true);
        }

        /// <summary>换片头歌名字体：立即重排预览字幕，让片头那行马上变样</summary>
        private void CmbTitleFont_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_titleFontSync) return;
            FontEntry fe = cmbTitleFont == null ? null : cmbTitleFont.SelectedItem as FontEntry;
            _titleFont = (fe == null || string.IsNullOrEmpty(fe.FamilyName)) ? null : fe;
            if (_lyrics != null && _lyrics.Lines.Count > 0 && _vlc.GetLength() > 0)
                RefreshPreviewSubtitle(_vlc.GetTime(), !_vlc.IsPlaying());
        }

        /// <summary>片头歌名字体族名（空=跟随正文字体）</summary>
        private string CurrentTitleFontName()
        {
            return (_titleFont == null || string.IsNullOrEmpty(_titleFont.FamilyName)) ? "" : _titleFont.FamilyName;
        }

        /// <summary>歌名字号的滑块显示（拖动时只更新数字，和正文字号滑块一致）</summary>
        private void SldTitleFont_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (txtTitleFontVal != null) txtTitleFontVal.Text = (int)sldTitleFont.Value + " px";
        }

        /// <summary>歌名字号（单独设置，默认 95）</summary>
        private int ReadTitleFontSize()
        {
            return Math.Max(24, Math.Min(240, (int)(sldTitleFont == null ? 95 : sldTitleFont.Value)));
        }

        /// <summary>歌名实际颜色（独立设置，默认白）</summary>
        private System.Drawing.Color ReadTitleColor()
        {
            return _titleColor;
        }

        /// <summary>片头整块高低（底边占画面高度的比例）</summary>
        private double ReadIntroBottomRatio()
        {
            double v = sldIntroPos == null ? 88 : sldIntroPos.Value;
            if (v < 50) v = 50;
            if (v > 95) v = 95;
            return v / 100.0;
        }

        private void SldIntroPos_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (txtIntroPosVal != null) txtIntroPosVal.Text = (int)sldIntroPos.Value + "%";
            if (_lyrics != null && _lyrics.Lines.Count > 0 && _vlc.GetLength() > 0)
                RefreshPreviewSubtitle(_vlc.GetTime(), !_vlc.IsPlaying());
        }

        /// <summary>片头「作者：」行内容（空=不显示）</summary>
        private string ReadAuthorText()
        {
            if (txtAuthor == null || chkAuthor == null || chkAuthor.IsChecked != true) return "";
            return (txtAuthor.Text ?? "").Trim();
        }

        private void TxtAuthor_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_lyrics != null && _lyrics.Lines.Count > 0 && _vlc.GetLength() > 0)
                RefreshPreviewSubtitle(_vlc.GetTime(), !_vlc.IsPlaying());
        }

        /// <summary>导入字体：复制到程序 fonts 目录并刷新下拉（绿色便携，换机器不掉字体）</summary>
        private void BtnBrowseFont_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "选择字幕字体";
            dlg.Filter = "字体文件|*.ttf;*.otf;*.ttc|所有文件|*.*";
            if (dlg.ShowDialog(this) != true) return;

            string src = dlg.FileName;
            if (FontCatalog.FamilyNameOf(src) == null)
            {
                MessageBox.Show(this, "这个文件读不出字体族名，可能不是有效的字体文件。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                string dir = AppPaths.Combine("fonts");
                Directory.CreateDirectory(dir);
                string dst = Path.Combine(dir, Path.GetFileName(src));
                if (!string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                    File.Copy(src, dst, true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "复制字体失败：" + ex.Message + "\n（仍可直接使用该字体，但换机器后可能丢失）",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                FontEntry direct = FontCatalog.MakeEntry(src);
                if (direct != null)
                {
                    FontPrivateLoad.EnsureLoaded(src);   // 私有加载：不复制到系统目录，预览也能用
                    _selectedFont = direct;
                    cmbFont.Items.Add(direct);
                    cmbFont.SelectedItem = direct;
                }
                return;
            }
            _selectedFont = FontCatalog.MakeEntry(Path.Combine(AppPaths.Combine("fonts"), Path.GetFileName(src)));
            LoadFonts();
            // 正在预览时换字体要重启播放器才看得到（libvlc 不支持中途换字幕源）
            if (_lyrics != null && _lyrics.Lines.Count > 0 && _vlc.GetLength() > 0)
                RefreshPreviewSubtitle(_vlc.GetTime(), !_vlc.IsPlaying());
            txtStatus.Text = "字体已导入：" + Path.GetFileName(src) + "（已直接加载，预览和导出都能用，不用装到本机）";
        }

        /// <summary>
        /// 扫描本机已安装字体，填充「本地字体」下拉（首次打开「其他」页时才扫，避免拖慢启动）。
        /// 这一路是关键：内嵌预览用 libvlc 的 libass，它只认系统已装字体，选这里的字体预览立刻就能看到。
        /// </summary>
        private void LoadLocalFonts()
        {
            if (cmbLocalFont == null || _localFontsLoaded) return;
            _localFontsLoaded = true;
            System.Collections.Generic.List<FontEntry> list = FontCatalog.ScanSystem();
            FontEntry keep = _selectedLocalFont;
            cmbLocalFont.Items.Clear();
            int sel = -1;
            for (int i = 0; i < list.Count; i++)
            {
                cmbLocalFont.Items.Add(list[i]);
                if (keep != null && string.Equals(list[i].FamilyName, keep.FamilyName, StringComparison.OrdinalIgnoreCase))
                    sel = i;
            }
            _fontSync = true;
            try { cmbLocalFont.SelectedIndex = sel; } finally { _fontSync = false; }
        }

        /// <summary>选中「字体（fonts 目录）」下拉：清掉本地字体选择，两者只用其一</summary>
        private void CmbFont_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_fontSync) return;
            FontEntry fe = cmbFont == null ? null : cmbFont.SelectedItem as FontEntry;
            if (fe == null) return;
            _selectedFont = fe;
            _fontSync = true;
            try { if (cmbLocalFont != null) cmbLocalFont.SelectedIndex = -1; } finally { _fontSync = false; }
            ApplyFontChange();
        }

        /// <summary>选中「本地字体」下拉：清掉 fonts 目录选择，并让预览马上按新字体重排</summary>
        private void CmbLocalFont_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_fontSync) return;
            FontEntry fe = cmbLocalFont == null ? null : cmbLocalFont.SelectedItem as FontEntry;
            if (fe == null) return;
            _selectedLocalFont = fe;
            _fontSync = true;
            try { if (cmbFont != null) cmbFont.SelectedIndex = -1; } finally { _fontSync = false; }
            ApplyFontChange();
        }

        /// <summary>
        /// 换字体的统一收尾：状态栏说明来源 + 立即重建预览字幕。
        /// libvlc 不支持中途换字幕源，只能重启播放器，所以会短暂重载并跳回原播放位置。
        /// </summary>
        private void ApplyFontChange()
        {
            FontEntry fe = SelectedFontEntry();
            if (txtStatus != null)
            {
                if (fe == null) txtStatus.Text = "字幕字体：程序自带（阿里巴巴普惠体 3.0）";
                else if (fe.IsSystem) txtStatus.Text = "字幕字体：" + fe.FamilyName + "（本机已装字体，预览与导出一致）";
                else txtStatus.Text = "字幕字体：" + fe.FamilyName + "（fonts 目录字体文件：预览已直接加载，导出也用它，无需安装）";
            }
            if (_lyrics != null && _lyrics.Lines.Count > 0 && _vlc.GetLength() > 0)
                RefreshPreviewSubtitle(_vlc.GetTime(), !_vlc.IsPlaying());
        }

        /// <summary>把选中的导入字体装到当前用户：装完内嵌预览才能按它渲染</summary>
        private void BtnInstallFont_Click(object sender, RoutedEventArgs e)
        {
            FontEntry fe = (cmbFont == null ? null : cmbFont.SelectedItem as FontEntry) ?? _selectedFont;
            if (fe == null || string.IsNullOrEmpty(fe.FilePath))
            {
                MessageBox.Show(this, "请先在上面的「字体」下拉里选中要安装的字体（fonts 目录里的 ttf/otf）。\n\n如果只是想换个字体看效果，直接用右边「本地字体」下拉选本机已装字体最快。",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (FontCatalog.IsInstalled(fe.FamilyName))
            {
                MessageBox.Show(this, "该字体（" + fe.FamilyName + "）已经装在本机了，可以直接在「本地字体」下拉里选它。",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                SelectLocalFont(fe.FamilyName);
                return;
            }
            string err;
            if (!FontInstaller.Install(fe.FilePath, fe.FamilyName, out err))
            {
                MessageBox.Show(this, "安装到本机失败：" + err + "\n\n可以手动双击字体文件，选「安装」后再回到这里选「本地字体」。",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            FontCatalog.ClearSystemCache();
            _localFontsLoaded = false;
            LoadLocalFonts();
            SelectLocalFont(fe.FamilyName);
            txtStatus.Text = "已安装到本机：" + fe.FamilyName + "（预览沿用「本地字体」这一项；如果画面还是旧字体，重启程序即可）";
        }

        /// <summary>在「本地字体」下拉里选中指定族名（装完字体后自动切过去，预览立刻生效）</summary>
        private void SelectLocalFont(string familyName)
        {
            if (cmbLocalFont == null || string.IsNullOrEmpty(familyName)) return;
            for (int i = 0; i < cmbLocalFont.Items.Count; i++)
            {
                FontEntry e = cmbLocalFont.Items[i] as FontEntry;
                if (e == null) continue;
                if (!string.Equals(e.FamilyName, familyName, StringComparison.OrdinalIgnoreCase)) continue;
                cmbLocalFont.SelectedIndex = i;
                return;
            }
        }

        /// <summary>当前选中字体：本地已装字体优先，其次 fonts 目录字体，都没有就返回 null（用程序自带）</summary>
        private FontEntry SelectedFontEntry()
        {
            FontEntry local = cmbLocalFont == null ? null : cmbLocalFont.SelectedItem as FontEntry;
            if (local != null) return local;
            FontEntry e = cmbFont == null ? null : cmbFont.SelectedItem as FontEntry;
            if (e != null) return e;
            return _selectedFont;
        }

        /// <summary>预览/导出共用的 ASS 字体族名</summary>
        private string CurrentFontName()
        {
            FontEntry e = SelectedFontEntry();
            return e == null ? AssBuilder.DefaultFontName : e.FamilyName;
        }

        /// <summary>选择水印图片</summary>
        private void BtnBrowseWatermark_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "选择水印图片（PNG 透明底最佳）";
            dlg.Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif|所有文件|*.*";
            if (dlg.ShowDialog(this) == true)
            {
                txtWatermark.Text = dlg.FileName;
                LoadWatermarkPreview(dlg.FileName);
                if (chkWatermark != null && chkWatermark.IsChecked != true) chkWatermark.IsChecked = true;
            }
        }

        /// <summary>
        /// 读取水印图片：记下宽高比并挂到预览画面上。
        /// 不再只是小缩略图，水印会按「位置 / 宽% / 不透明度」叠到真实视频帧上，跟导出结果对应。
        /// </summary>
        private void LoadWatermarkPreview(string path)
        {
            if (imgWmOverlay == null) return;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    imgWmOverlay.Source = null;
                    _wmImagePath = null;
                    _wmImageAspect = 0;
                    UpdateWmOverlay();
                    return;
                }
                if (string.Equals(path, _wmImagePath, StringComparison.OrdinalIgnoreCase) && imgWmOverlay.Source != null)
                {
                    UpdateWmOverlay();
                    return;   // 同一张图不重复解码
                }
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path);
                bmp.EndInit();
                bmp.Freeze();
                _wmImageAspect = bmp.PixelWidth > 0 ? (double)bmp.PixelHeight / bmp.PixelWidth : 0.5;
                imgWmOverlay.Source = bmp;
                _wmImagePath = path;
            }
            catch
            {
                imgWmOverlay.Source = null;
                _wmImagePath = null;
                _wmImageAspect = 0;
            }
            UpdateWmOverlay();
        }

        /// <summary>手动输入/粘贴水印图片路径时也立刻刷新效果预览</summary>
        private void TxtWatermark_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (imgWmOverlay == null) return;
            string p = txtWatermark == null ? "" : txtWatermark.Text.Trim();
            if (p.Length > 0 && File.Exists(p)) LoadWatermarkPreview(p);
            else UpdateWmOverlay();
        }

        /// <summary>
        /// 把水印叠到预览画面上：算法与 ffmpeg overlay 对齐
        /// （宽 = 画面宽度 × 宽%，高 = 画面高度 × 高%（留空则按原图宽高比）；
        ///   位置 = 九宫格，或「自由位置」下的 X/Y 百分比；不透明度直接映射）。
        /// </summary>
        private void UpdateWmOverlay()
        {
            if (imgWmOverlay == null || wmPreviewHost == null) return;
            bool on = chkWatermark != null && chkWatermark.IsChecked == true;
            string path = txtWatermark == null ? "" : txtWatermark.Text.Trim();
            if (!on || path.Length == 0 || !File.Exists(path))
            {
                imgWmOverlay.Visibility = Visibility.Collapsed;
                UpdateWmBigPreview();
                return;
            }
            if (imgWmOverlay.Source == null) { LoadWatermarkPreview(path); return; }

            double boxW = wmPreviewHost.ActualWidth;
            double boxH = wmPreviewHost.ActualHeight;
            if (boxW <= 1) boxW = 234;
            if (boxH <= 1) boxH = 132;
            LayoutWmOverlay(imgWmOverlay, boxW, boxH);
            imgWmOverlay.Visibility = Visibility.Visible;
            UpdateWmBigPreview();   // 放大窗开着时一起跟着变
        }

        /// <summary>
        /// 按给定预览区尺寸摆一张水印图（小预览和放大预览共用同一套换算，两边看到的一致）：
        /// 宽 = 区域宽 × 宽%，高 = 区域高 × 高%（留空则按原图宽高比）；
        /// 位置 = 九宫格，或「自由位置」的 X/Y 百分比；不透明度直接映射。
        /// </summary>
        private void LayoutWmOverlay(Image target, double boxW, double boxH)
        {
            if (target == null || boxW <= 0 || boxH <= 0) return;

            // 水印宽度按百分比缩放（导出的 5%~80% 限制保持一致）
            int pct = ParseIntRange(txtWmWidth == null ? "" : txtWmWidth.Text, 18, 5, 80);
            double w = boxW * pct / 100.0;
            if (w < 6) w = 6;
            if (w > boxW) w = boxW;

            // 高度：填了百分比就按画面高度算（可与宽度不成比例），留空则按原图宽高比
            int hPct = ReadWmHeightPercent();
            double h;
            if (hPct > 0) h = boxH * hPct / 100.0;
            else h = w * (_wmImageAspect > 0 ? _wmImageAspect : 0.5);
            if (h < 6) h = 6;
            if (h > boxH) h = boxH;

            target.Width = w;
            target.Height = h;
            target.Opacity = ParseIntRange(txtWmAlpha == null ? "" : txtWmAlpha.Text, 60, 0, 100) / 100.0;

            if (chkWmFree != null && chkWmFree.IsChecked == true)
            {
                // 自由位置：X/Y 百分比铺在"可移动范围"里，跟导出的 (W-w)*x% / (H-h)*y% 一致
                _wmXPercent = ParseIntRange(txtWmX == null ? "" : txtWmX.Text, 100, 0, 100);
                _wmYPercent = ParseIntRange(txtWmY == null ? "" : txtWmY.Text, 100, 0, 100);
                if (!_wmDragging && !_wmBigDragging) SyncWmXYText();
                double availW = Math.Max(0, boxW - w);
                double availH = Math.Max(0, boxH - h);
                target.HorizontalAlignment = HorizontalAlignment.Left;
                target.VerticalAlignment = VerticalAlignment.Top;
                target.Margin = new Thickness(availW * _wmXPercent / 100.0, availH * _wmYPercent / 100.0, 0, 0);
            }
            else
            {
                // 九宫格：0-2 上排、3-5 中排、6-8 下排；每排左/中/右
                int idx = cmbWmPos == null ? 8 : Math.Max(0, Math.Min(8, cmbWmPos.SelectedIndex));
                double m = boxW * WmMarginRatio();
                target.HorizontalAlignment = (idx % 3 == 0) ? HorizontalAlignment.Left
                                               : (idx % 3 == 1) ? HorizontalAlignment.Center
                                                                : HorizontalAlignment.Right;
                target.VerticalAlignment = (idx < 3) ? VerticalAlignment.Top
                                              : (idx < 6) ? VerticalAlignment.Center
                                                          : VerticalAlignment.Bottom;
                target.Margin = new Thickness((idx % 3 == 0) ? m : 0,
                                              (idx < 3) ? m : 0,
                                              (idx % 3 == 2) ? m : 0,
                                              (idx >= 6) ? m : 0);
            }
        }

        /// <summary>高度百分比：留空 / 0 = 按原图宽高比（返回 0）</summary>
        private int ReadWmHeightPercent()
        {
            string t = txtWmHeight == null ? "" : txtWmHeight.Text.Trim();
            if (t.Length == 0) return 0;
            int v;
            if (!int.TryParse(t, out v)) return 0;
            if (v <= 0) return 0;
            return Math.Min(100, v);
        }

        /// <summary>把内部记录的自由位置写回 X / Y 输入框（拖动时用，避免反复解析文本抖动）</summary>
        private void SyncWmXYText()
        {
            if (txtWmX != null && txtWmX.Text.Trim() != _wmXPercent.ToString())
                txtWmX.Text = _wmXPercent.ToString();
            if (txtWmY != null && txtWmY.Text.Trim() != _wmYPercent.ToString())
                txtWmY.Text = _wmYPercent.ToString();
        }

        /// <summary>在预览里按下水印：开始拖动（自动切到自由位置）</summary>
        private void WmOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (chkWmFree == null || chkWatermark == null || chkWatermark.IsChecked != true) return;
            // 从九宫格切到自由位置时，先把当前位置换算成百分比，水印不会跳
            if (chkWmFree.IsChecked != true)
            {
                CaptureFreePercentFromGrid();
                chkWmFree.IsChecked = true;   // 触发 WmParam_Changed → 重排
            }
            Point p = e.GetPosition(wmPreviewHost);
            _wmGrabOffset = new Point(p.X - imgWmOverlay.Margin.Left, p.Y - imgWmOverlay.Margin.Top);
            _wmDragging = true;
            _wmXYTouched = true;
            imgWmOverlay.CaptureMouse();
            e.Handled = true;
        }

        /// <summary>拖动中：把水印限制在预览画面内，并把位置换算成 X / Y 百分比</summary>
        private void WmHost_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_wmDragging || imgWmOverlay == null || wmPreviewHost == null) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndWmDrag();
                return;
            }
            DragWm(wmPreviewHost, imgWmOverlay, e.GetPosition(wmPreviewHost), _wmGrabOffset);
            e.Handled = true;
        }

        /// <summary>
        /// 拖动水印的公共算法（小预览和放大窗共用）：
        /// 位置卡在区域内，换成 X / Y 百分比写回输入框，另一个预览跟着百分比同步。
        /// </summary>
        private void DragWm(FrameworkElement host, Image target, Point p, Point grab)
        {
            if (host == null || target == null) return;
            double boxW = host.ActualWidth;
            double boxH = host.ActualHeight;
            double w = target.Width > 0 ? target.Width : 0;
            double h = target.Height > 0 ? target.Height : 0;
            double availW = Math.Max(0, boxW - w);
            double availH = Math.Max(0, boxH - h);

            double left = p.X - grab.X;
            double top = p.Y - grab.Y;
            if (left < 0) left = 0;
            if (left > availW) left = availW;
            if (top < 0) top = 0;
            if (top > availH) top = availH;

            _wmXPercent = availW > 0.5 ? (int)Math.Round(left / availW * 100.0) : 100;
            _wmYPercent = availH > 0.5 ? (int)Math.Round(top / availH * 100.0) : 100;
            if (_wmXPercent < 0) _wmXPercent = 0; else if (_wmXPercent > 100) _wmXPercent = 100;
            if (_wmYPercent < 0) _wmYPercent = 0; else if (_wmYPercent > 100) _wmYPercent = 100;

            // 正在拖的这张按像素走（手感细腻），另一张按百分比跟随
            target.Margin = new Thickness(left, top, 0, 0);
            SyncWmXYText();
            if (target == imgWmOverlay) UpdateWmBigPreview();
            else UpdateWmOverlay();
        }

        /// <summary>松开鼠标：结束拖动；没拖动就是单击小预览 → 放大显示</summary>
        private void WmHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_wmDragging)
            {
                EndWmDrag();
                return;
            }
            OpenWmBigPreview();
        }

        private void EndWmDrag()
        {
            if (!_wmDragging) return;
            _wmDragging = false;
            if (imgWmOverlay != null && imgWmOverlay.IsMouseCaptured) imgWmOverlay.ReleaseMouseCapture();
            UpdateWmOverlay();
        }

        // ---------------- 水印放大预览：点小预览弹出，里面也能拖 ----------------

        /// <summary>打开（或激活）水印放大预览窗，尺寸按屏幕大小取 16:9 大图</summary>
        private void OpenWmBigPreview()
        {
            if (_wmBig != null) { _wmBig.Activate(); return; }
            if (chkWatermark == null || chkWatermark.IsChecked != true) return;   // 没开水印不用放大

            double sw = SystemParameters.WorkArea.Width;
            double sh = SystemParameters.WorkArea.Height;
            double h = sh * 0.72;
            double w = h * 16.0 / 9.0;
            if (w > sw * 0.86) { w = sw * 0.86; h = w * 9.0 / 16.0; }
            if (w < 520) w = 520;
            if (h < 320) h = 320;

            WmPreviewWindow win = new WmPreviewWindow(this, w, h);
            win.ImgOverlay.MouseLeftButtonDown += WmBig_Overlay_MouseLeftButtonDown;
            win.Host.MouseMove += WmBig_MouseMove;
            win.Host.MouseLeftButtonUp += WmBig_MouseLeftButtonUp;
            win.Host.SizeChanged += WmBig_SizeChanged;
            win.Closed += WmBig_Closed;
            _wmBig = win;

            UpdateWmBigPreview();
            win.Show();
            win.Activate();
        }

        private void WmBig_Closed(object sender, EventArgs e)
        {
            _wmBigDragging = false;
            _wmBig = null;
        }

        /// <summary>放大窗尺寸变了（用户拉伸）→ 按新尺寸重摆水印</summary>
        private void WmBig_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateWmBigPreview();
        }

        /// <summary>把当前底图与水印同步到放大窗（开关、宽高、位置、不透明度变了都走这里）</summary>
        private void UpdateWmBigPreview()
        {
            if (_wmBig == null) return;
            try
            {
                if (imgWmFrame != null) _wmBig.ImgFrame.Source = imgWmFrame.Source;

                bool on = chkWatermark != null && chkWatermark.IsChecked == true;
                string path = txtWatermark == null ? "" : txtWatermark.Text.Trim();
                bool hasWm = on && imgWmOverlay != null && imgWmOverlay.Source != null
                             && path.Length > 0 && File.Exists(path);
                if (!hasWm)
                {
                    _wmBig.ImgOverlay.Visibility = Visibility.Collapsed;
                    _wmBig.Tip.Visibility = (imgWmFrame != null && imgWmFrame.Source != null)
                        ? Visibility.Collapsed : Visibility.Visible;
                    return;
                }

                _wmBig.ImgOverlay.Source = imgWmOverlay.Source;
                double boxW = _wmBig.Host.ActualWidth;
                double boxH = _wmBig.Host.ActualHeight;
                if (boxW <= 1 || boxH <= 1) return;   // 还没布局完，SizeChanged 会再调
                LayoutWmOverlay(_wmBig.ImgOverlay, boxW, boxH);
                _wmBig.ImgOverlay.Visibility = Visibility.Visible;
                _wmBig.Tip.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        /// <summary>放大窗里按下水印：开始拖动（与九宫格互斥，自动切自由位置）</summary>
        private void WmBig_Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_wmBig == null) return;
            if (chkWatermark == null || chkWatermark.IsChecked != true) return;
            if (chkWmFree != null && chkWmFree.IsChecked != true)
            {
                CaptureFreePercentFromGrid();
                chkWmFree.IsChecked = true;
            }
            Point p = e.GetPosition(_wmBig.Host);
            _wmBigGrab = new Point(p.X - _wmBig.ImgOverlay.Margin.Left, p.Y - _wmBig.ImgOverlay.Margin.Top);
            _wmBigDragging = true;
            _wmXYTouched = true;
            _wmBig.ImgOverlay.CaptureMouse();
            e.Handled = true;
        }

        private void WmBig_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_wmBigDragging || _wmBig == null) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndWmBigDrag();
                return;
            }
            DragWm(_wmBig.Host, _wmBig.ImgOverlay, e.GetPosition(_wmBig.Host), _wmBigGrab);
            e.Handled = true;
        }

        private void WmBig_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            EndWmBigDrag();
        }

        private void EndWmBigDrag()
        {
            if (!_wmBigDragging) return;
            _wmBigDragging = false;
            if (_wmBig != null && _wmBig.ImgOverlay.IsMouseCaptured) _wmBig.ImgOverlay.ReleaseMouseCapture();
            UpdateWmOverlay();
        }

        /// <summary>按九宫格当前摆放位置，反算出 X / Y 百分比（切到自由位置时衔接用）</summary>
        private void CaptureFreePercentFromGrid()
        {
            int idx = cmbWmPos == null ? 8 : Math.Max(0, Math.Min(8, cmbWmPos.SelectedIndex));
            _wmXPercent = (idx % 3 == 0) ? 0 : (idx % 3 == 1) ? 50 : 100;
            _wmYPercent = (idx < 3) ? 0 : (idx < 6) ? 50 : 100;
            SyncWmXYText();
        }

        /// <summary>预览区尺寸变化（窗口缩放）→ 水印重新按百分比摆放</summary>
        private void WmHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateWmOverlay();
        }

        /// <summary>导出时水印边距是画面宽度上的 24px；预览按同样的比例折算，位置看起来才一致</summary>
        private double WmMarginRatio()
        {
            int tw = _wmOutWidth;
            switch (ReadSizeMode())
            {
                case OutputSizeMode.Hd1080: tw = 1920; break;
                case OutputSizeMode.Hd720: tw = 1280; break;
                case OutputSizeMode.Hd480: tw = 854; break;
            }
            if (tw <= 0) tw = 1920;
            return 24.0 / tw;
        }

        /// <summary>位置/宽度/高度/不透明度改了 → 预览立刻重排（不重新抓帧）</summary>
        private void WmParam_Changed(object sender, RoutedEventArgs e)
        {
            bool on = chkWatermark != null && chkWatermark.IsChecked == true;
            bool free = on && chkWmFree != null && chkWmFree.IsChecked == true;
            if (txtWmX != null) txtWmX.IsEnabled = free;
            if (txtWmY != null) txtWmY.IsEnabled = free;
            if (cmbWmPos != null) cmbWmPos.IsEnabled = on && !free;
            UpdateWmOverlay();
        }

        /// <summary>勾上「自由位置」：还没手动调过就按当前九宫格位置衔接，水印不跳</summary>
        private void ChkWmFree_Checked(object sender, RoutedEventArgs e)
        {
            if (!_wmXYTouched) CaptureFreePercentFromGrid();
            WmParam_Changed(sender, e);
        }

        /// <summary>取消「自由位置」：回到九宫格，之后重新勾选时按九宫格位置重新衔接</summary>
        private void ChkWmFree_Unchecked(object sender, RoutedEventArgs e)
        {
            _wmXYTouched = false;
            WmParam_Changed(sender, e);
        }

        /// <summary>手动改了 X / Y：记住用户的选择，之后勾「自由位置」不再用九宫格覆盖</summary>
        private void WmXY_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            _wmXYTouched = true;
            WmParam_Changed(sender, e);
        }

        /// <summary>「取当前画面」：按当前播放位置重新抓一帧当预览底图</summary>
        private void BtnWmFrame_Click(object sender, RoutedEventArgs e)
        {
            RefreshWmFrame();
        }

        /// <summary>
        /// 抓一帧当前视频画面做水印预览底图（后台跑 ffmpeg，不卡界面）。
        /// 有正在播放就用播放位置，没播放就取第 1.2 秒。
        /// </summary>
        private void RefreshWmFrame()
        {
            if (imgWmFrame == null) return;
            string src = txtVideo == null ? "" : txtVideo.Text.Trim();
            if (src.Length == 0 || !File.Exists(src))
            {
                imgWmFrame.Source = null;
                if (txtWmPrevTip != null)
                {
                    txtWmPrevTip.Text = "先选好视频，这里显示实际画面";
                    txtWmPrevTip.Visibility = Visibility.Visible;
                }
                return;
            }

            long pos = (_vlc != null && _vlc.GetLength() > 0) ? _vlc.GetTime() : 1200;
            int seq = ++_wmFrameSeq;
            string ffmpeg = txtFfmpeg == null ? "" : txtFfmpeg.Text.Trim();
            string dir = _exporter.TempDir;
            string old = _wmFramePath;
            OutputSizeMode sizeMode = ReadSizeMode();
            if (txtWmPrevTip != null)
            {
                txtWmPrevTip.Text = "正在抓取画面…";
                txtWmPrevTip.Visibility = Visibility.Visible;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                string got = null;
                int outW = 0;
                try
                {
                    Directory.CreateDirectory(dir);
                    got = MvExporter.CaptureFrame(ffmpeg, src, pos, Path.Combine(dir, "wm_frame_" + seq + ".jpg"));

                    // 顺手探一下子分辨率：水印边距要按输出宽度折算，位置才和导出对上
                    int vw, vh;
                    double dur;
                    if (_exporter.ProbeVideo(src, out vw, out vh, out dur))
                    {
                        int tw, th;
                        MvExporter.ComputeTargetSize(vw, vh, sizeMode, out tw, out th);
                        outW = tw;
                    }
                }
                catch { got = null; }

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (seq != _wmFrameSeq) { DeleteQuietly(got); return; }   // 已有更新的请求
                    if (outW > 0) _wmOutWidth = outW;
                    if (got == null)
                    {
                        if (txtWmPrevTip != null) txtWmPrevTip.Text = "取画面失败（检查 ffmpeg 路径）";
                        return;
                    }
                    try
                    {
                        BitmapImage bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.UriSource = new Uri(got);
                        bmp.EndInit();
                        bmp.Freeze();
                        imgWmFrame.Source = bmp;
                        if (txtWmPrevTip != null) txtWmPrevTip.Visibility = Visibility.Collapsed;
                    }
                    catch { }
                    if (!string.IsNullOrEmpty(old) && !string.Equals(old, got, StringComparison.OrdinalIgnoreCase))
                        DeleteQuietly(old);
                    _wmFramePath = got;
                    UpdateWmOverlay();
                }));
            });
        }

        private static void DeleteQuietly(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        /// <summary>水印开关：控制相关控件可用状态，并立刻刷新效果预览</summary>
        private void ChkWatermark_Checked(object sender, RoutedEventArgs e)
        {
            bool on = chkWatermark != null && chkWatermark.IsChecked == true;
            if (txtWatermark != null) txtWatermark.IsEnabled = on;
            if (cmbWmPos != null) cmbWmPos.IsEnabled = on;
            if (txtWmWidth != null) txtWmWidth.IsEnabled = on;
            if (txtWmHeight != null) txtWmHeight.IsEnabled = on;
            if (txtWmAlpha != null) txtWmAlpha.IsEnabled = on;
            if (chkWmFree != null) chkWmFree.IsEnabled = on;
            bool free = on && chkWmFree != null && chkWmFree.IsChecked == true;
            if (txtWmX != null) txtWmX.IsEnabled = free;
            if (txtWmY != null) txtWmY.IsEnabled = free;
            if (cmbWmPos != null) cmbWmPos.IsEnabled = on && !free;   // 自由位置时九宫格不参与
            if (on && imgWmFrame != null && imgWmFrame.Source == null) RefreshWmFrame();
            UpdateWmOverlay();
        }

        /// <summary>内嵌字幕开关：内嵌模式固定 MKV，并把输出后缀同步过去</summary>
        private void ChkSoftSub_Checked(object sender, RoutedEventArgs e)
        {
            bool on = chkSoftSub != null && chkSoftSub.IsChecked == true;
            if (txtExportHint != null)
            {
                txtExportHint.Text = on
                    ? "内嵌字幕：固定输出 MKV，画面不烧字（可开关字幕）；选 1080p/720p 会重新编码，源分辨率则直接封装"
                    : "烧录字幕：字幕直接压进画面，任何播放器都能看到";
            }
            if (on && txtOut != null)
            {
                string p = txtOut.Text.Trim();
                if (p.Length > 0 && !p.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase))
                    txtOut.Text = Path.ChangeExtension(p, ".mkv");
            }
        }

        /// <summary>打开「音频转码」窗口：音频/视频 → AAC（视频取第 1 条音轨；多文件排队，非模态，不挡主界面）</summary>
        private void BtnAudio_Click(object sender, RoutedEventArgs e)
        {
            if (_audioWin != null)
            {
                _audioWin.Activate();
                return;
            }
            _audioWin = new AudioConvertWindow(txtFfmpeg.Text.Trim());
            _audioWin.Owner = this;
            _audioWin.Closed += delegate { _audioWin = null; };
            _audioWin.Show();
        }

        /// <summary>打开「伴奏分离」窗口：本地离线把人声 / 伴奏拆开，可把伴奏合成回原视频</summary>
        /// <summary>视频混音轨：选视频 + 音频，合成双音轨 mp4</summary>
        private void BtnMixTrack_Click(object sender, RoutedEventArgs e)
        {
            if (_mixWin != null)
            {
                _mixWin.Activate();
                return;
            }
            _mixWin = new MixTrackWindow(txtFfmpeg.Text.Trim(), AppPaths.Combine("ffprobe.exe"));
            _mixWin.Owner = this;
            _mixWin.Closed += delegate { _mixWin = null; };

            // 主界面已经载入视频时，默认把它填进去，省一步
            if (!string.IsNullOrWhiteSpace(txtVideo.Text) && File.Exists(txtVideo.Text.Trim()))
                _mixWin.SetVideo(txtVideo.Text.Trim());

            _mixWin.Show();
        }

        /// <summary>打开「音量归一化」窗口：独立批量处理，和三个队列毫无关系</summary>
        private void BtnLoudnorm_Click(object sender, RoutedEventArgs e)
        {
            if (_loudWin != null)
            {
                _loudWin.Activate();
                return;
            }
            _loudWin = new LoudnormWindow(txtFfmpeg.Text.Trim());
            _loudWin.Owner = this;
            _loudWin.Closed += delegate { _loudWin = null; };
            _loudWin.Show();
        }

        /// <summary>打开「伴奏分离」窗口：本地离线拆人声 / 伴奏，加入分离队列后出双音轨视频</summary>
        private void BtnSeparate_Click(object sender, RoutedEventArgs e)
        {
            if (_sepWin != null)
            {
                _sepWin.Activate();
                return;
            }
            _sepWin = new SeparateWindow(txtFfmpeg.Text.Trim());
            _sepWin.Owner = this;
            _sepWin.Closed += delegate { _sepWin = null; };

            // 「打开分离队列」由主窗口统一打开，保证只有一个队列窗口实例
            _sepWin.SetQueueOpenCallback(delegate { OpenQueueWindow(TaskKind.Separation); });

            // 当前已有视频时，默认把它加进待分离列表
            string cur = txtVideo == null ? "" : txtVideo.Text.Trim();
            if (!string.IsNullOrEmpty(cur) && File.Exists(cur)) _sepWin.SetInputFile(cur);

            _sepWin.Show();
        }

        /// <summary>打开「一键制作队列」窗口（里面可以批量添加视频）</summary>
        private void BtnOneClick_Click(object sender, RoutedEventArgs e)
        {
            OpenQueueWindow(TaskKind.OneClick);
        }

        /// <summary>加入「一键制作」队列：分离伴奏 → 伴奏转 AAC → 烧双排歌词 → 双音轨封装（1 原唱 / 2 伴奏）</summary>
        private void BtnAddOneClick_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtVideo.Text) || !File.Exists(txtVideo.Text))
            {
                MessageBox.Show(this, "请先选择存在的视频文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_lyrics == null || _lyrics.Lines.Count == 0)
            {
                MessageBox.Show(this, "请先加载歌词文件（一键制作要烧双排歌词）。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string reason;
            if (!SeparatorEngine.IsAvailable(out reason))
            {
                MessageBox.Show(this, "伴奏分离引擎不可用：" + reason + "\n\n一键制作需要本地分离模块（plugins\\separator）。",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ExportOptions options = BuildExportOptions();
            // 双音轨必须是 mp4（MKV 也能放，但这里统一 mp4，播放器/大屏兼容性好）
            options.SoftSubtitleMkv = false;
            options.ContainerExt = ".mp4";
            if (options.WatermarkEnabled && !File.Exists(options.WatermarkPath))
            {
                MessageBox.Show(this, "水印图片不存在：" + options.WatermarkPath + "\n请重新选择，或取消勾选「图片水印」。",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 一键制作固定命名：源文件名 + _双排字幕_双音轨（输出目录沿用「输出文件」所在的目录）
            string outDir = "";
            try { if (!string.IsNullOrEmpty(txtOut.Text.Trim())) outDir = Path.GetDirectoryName(txtOut.Text.Trim()); }
            catch { }
            string outPath = BuildQueueOutPath(txtVideo.Text.Trim(), "_双排字幕_双音轨", ".mp4", outDir);

            // 参数已在编辑面板调好 → 这里只确认分离模型 + 伴奏码率
            var dlg = new OneClickConfirmWindow(txtVideo.Text.Trim(), txtKrc.Text.Trim(), outPath, options, "", 128);
            dlg.Owner = this;
            if (dlg.ShowDialog() != true) return;

            if (File.Exists(outPath))
            {
                if (MessageBox.Show(this, "输出文件已存在，队列执行时会覆盖：\n" + outPath + "\n\n继续加入队列？",
                                    "确认", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                    return;
            }

            TaskQueueService.Add(txtVideo.Text.Trim(), txtKrc.Text.Trim(), outPath, options, _lyrics,
                                 TaskKind.OneClick, dlg.ModelFile, dlg.Bitrate, dlg.Denoise, dlg.UseVocalsAsInst,
                                 true, true);
            txtLog.Text = "已加入一键制作队列（" + TaskQueueService.Tasks.Count + " 个任务），在队列里选并行数后点「开始执行」";
            OpenQueueWindow(TaskKind.OneClick);
        }


        /// <summary>供其他窗口调用：切换当前视频并立即加载预览</summary>
        public void LoadVideoFromOutside(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            txtVideo.Text = path;
            BtnPlay_Click(null, null);
        }

        /// <summary>队列变化时刷新顶栏按钮上的计数</summary>
        private void QueueChanged(object sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { QueueChanged(sender, e); }));
                return;
            }
            UpdateQueueBadge();
        }

        private void UpdateQueueBadge()
        {
            int sub = 0, one = 0, sep = 0;
            for (int i = 0; i < TaskQueueService.Tasks.Count; i++)
            {
                MvTask t = TaskQueueService.Tasks[i];
                if (t.Kind == TaskKind.OneClick) one++;
                else if (t.Kind == TaskKind.Separation) sep++;
                else sub++;
            }
            btnQueue.Content = "字幕队列 " + sub;
            btnOneClick.Content = "一键制作 " + one;
            if (btnSepQueue != null) btnSepQueue.Content = "分离队列 " + sep;
        }

        /// <summary>打开任务队列窗口（非模态：主界面继续编辑下一首）</summary>
        private void BtnQueue_Click(object sender, RoutedEventArgs e)
        {
            OpenQueueWindow(TaskKind.Subtitle);
        }

        /// <summary>打开「伴奏分离队列」窗口（分离伴奏 / 可选合成双音轨）</summary>
        private void BtnSepQueue_Click(object sender, RoutedEventArgs e)
        {
            OpenQueueWindow(TaskKind.Separation);
        }

        /// <summary>
        /// 打开队列窗口（字幕 / 一键制作 / 伴奏分离三类；共用同一后台执行器，同时只允许一个在跑）
        /// </summary>
        private void OpenQueueWindow(TaskKind kind)
        {
            TaskQueueWindow win = null;
            if (kind == TaskKind.OneClick) win = _oneClickQueueWin;
            else if (kind == TaskKind.Separation) win = _sepQueueWin;
            else win = _queueWin;

            if (win != null)
            {
                if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
                win.Activate();
                return;
            }
            win = new TaskQueueWindow(txtFfmpeg.Text.Trim(), kind);
            win.Owner = this;
            if (kind == TaskKind.OneClick) { _oneClickQueueWin = win; win.Closed += delegate { _oneClickQueueWin = null; }; }
            else if (kind == TaskKind.Separation) { _sepQueueWin = win; win.Closed += delegate { _sepQueueWin = null; }; }
            else { _queueWin = win; win.Closed += delegate { _queueWin = null; }; }
            win.Show();
        }

        /// <summary>队列输出路径：输出目录（没填就用源文件目录）+ 源文件名 + 后缀</summary>
        private static string BuildQueueOutPath(string videoPath, string suffix, string ext, string preferDir)
        {
            string dir = preferDir;
            try { if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = Path.GetDirectoryName(videoPath); }
            catch { }
            string name = Path.GetFileNameWithoutExtension(videoPath) + suffix + ext;
            if (string.IsNullOrEmpty(dir)) return name;
            return Path.Combine(dir, name);
        }

        /// <summary>把当前视频 + 歌词 + 这套参数快照加进任务队列（不动主界面状态）</summary>
        private void BtnAddQueue_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtVideo.Text) || !File.Exists(txtVideo.Text))
            {
                MessageBox.Show(this, "请先选择存在的视频文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_lyrics == null || _lyrics.Lines.Count == 0)
            {
                MessageBox.Show(this, "请先加载歌词文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ExportOptions options = BuildExportOptions();
            string wantExt = options.SoftSubtitleMkv ? ".mkv" : ((cmbFormat.SelectedIndex % 2 == 1) ? ".mkv" : ".mp4");
            if (options.WatermarkEnabled && !File.Exists(options.WatermarkPath))
            {
                MessageBox.Show(this, "水印图片不存在：" + options.WatermarkPath + "\n请重新选择，或取消勾选「图片水印」。",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            options.ContainerExt = wantExt;

            // 字幕队列固定命名：源文件名 + _双排字幕（输出目录沿用「输出文件」所在的目录）
            string outDir = "";
            try { if (!string.IsNullOrEmpty(txtOut.Text.Trim())) outDir = Path.GetDirectoryName(txtOut.Text.Trim()); }
            catch { }
            string outPath = BuildQueueOutPath(txtVideo.Text.Trim(), "_双排字幕", wantExt, outDir);
            txtOut.Text = outPath;
            if (File.Exists(outPath))
            {
                if (MessageBox.Show(this, "输出文件已存在，队列执行时会覆盖：\n" + outPath + "\n\n继续加入队列？",
                                    "确认", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                    return;
            }

            TaskQueueService.Add(txtVideo.Text.Trim(), txtKrc.Text.Trim(), outPath, options, _lyrics);
            txtLog.Text = "已加入字幕队列（" + TaskQueueService.Tasks.Count + " 个任务），在队列里选并行数后点「开始执行」";
            OpenQueueWindow(TaskKind.Subtitle);
        }

        /// <summary>当前界面设置收集成导出参数（单首导出与批量共用，保证两边一致）</summary>
        private ExportOptions BuildExportOptions()
        {
            ExportOptions options = new ExportOptions();
            options.ShowNextLine = chkDual.IsChecked == true;
            switch (cmbQuality.SelectedIndex)
            {
                case 0: options.Crf = 18; options.Preset = "medium"; break;
                case 1: options.Crf = 20; options.Preset = "medium"; break;
                case 2: options.Crf = 23; options.Preset = "faster"; break;
                default: options.Crf = 26; options.Preset = "faster"; break;
            }
            options.VideoCodec = (cmbFormat.SelectedIndex >= 2) ? "libx265" : "libx264";
            options.FontSize = (int)sldFont.Value;
            options.TextColor = ToAssColor(_textColor);
            options.KaraokeColor = ToAssColor(_karaokeColor);
            options.TitleColor = ToAssColor(ReadTitleColor());
            options.TimeOffsetMs = ReadOffsetMs();
            FontEntry fe = SelectedFontEntry();
            options.FontName = fe == null ? AssBuilder.DefaultFontName : fe.FamilyName;
            options.FontFilePath = fe == null ? "" : fe.FilePath;
            options.TitleFontName = CurrentTitleFontName();
            options.TitleFontFilePath = _titleFont == null ? "" : _titleFont.FilePath;
            options.TitleFontSize = ReadTitleFontSize();
            options.AuthorText = ReadAuthorText();
            options.IntroBottomRatio = ReadIntroBottomRatio();
            options.Effect = ReadEffect();
            options.Countdown = chkCountdown.IsChecked == true;
            options.CountdownChar = ReadCountdownChar();
            options.CountdownColor = ToAssColor(_countdownColor);
            options.ShowInfo = chkInfo.IsChecked == true;

            options.SizeMode = ReadSizeMode();
            options.SoftSubtitleMkv = chkSoftSub.IsChecked == true;
            options.UseHardwareAcceleration = chkHwAccel.IsChecked == true;
            options.ContainerExt = options.SoftSubtitleMkv ? ".mkv" :
                ((cmbFormat.SelectedIndex % 2 == 1) ? ".mkv" : ".mp4");

            options.WatermarkEnabled = chkWatermark.IsChecked == true;
            options.WatermarkPath = txtWatermark.Text.Trim();
            options.WatermarkPosition = (WatermarkPos)Math.Max(0, Math.Min(8, cmbWmPos.SelectedIndex));
            options.WatermarkWidthPercent = ParseIntRange(txtWmWidth.Text, 18, 5, 80);
            options.WatermarkHeightPercent = ReadWmHeightPercent();
            options.WatermarkFreePosition = chkWmFree.IsChecked == true;
            options.WatermarkXPercent = ParseIntRange(txtWmX.Text, 100, 0, 100);
            options.WatermarkYPercent = ParseIntRange(txtWmY.Text, 100, 0, 100);
            options.WatermarkOpacity = ParseIntRange(txtWmAlpha.Text, 60, 0, 100);
            return options;
        }

        private OutputSizeMode ReadSizeMode()
        {
            switch (cmbSize.SelectedIndex)
            {
                case 1: return OutputSizeMode.Hd1080;
                case 2: return OutputSizeMode.Hd720;
                case 3: return OutputSizeMode.Hd480;
                default: return OutputSizeMode.Source;
            }
        }

        /// <summary>参数区标签切换（用 RadioButton 胶囊模拟 Tab，避免默认 TabControl 的浅色模板）</summary>
        private void NavTab_Checked(object sender, RoutedEventArgs e)
        {
            if (panelStyle == null) return;
            panelStyle.Visibility = (navStyle.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
            panelOut.Visibility = (navOut.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
            panelAlign.Visibility = (navAlign.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;
            panelWater.Visibility = (navWater.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;

            // 字体/水印这两页要现算数据：本地字体列表首次进页才扫（不拖慢启动），水印页进来先抓一帧当底图
            if (navAlign.IsChecked == true) LoadLocalFonts();
            if (navWater.IsChecked == true && imgWmFrame != null && imgWmFrame.Source == null) RefreshWmFrame();
        }

        private static int ParseIntRange(string text, int fallback, int min, int max)
        {
            int v;
            if (!int.TryParse((text == null ? "" : text.Trim()), out v)) return fallback;
            if (v < min) v = min;
            if (v > max) v = max;
            return v;
        }


        /// <summary>当前选择的卡拉OK特效</summary>
        private KaraokeEffect ReadEffect()
        {
            if (cmbEffect == null) return KaraokeEffect.Sweep;
            switch (cmbEffect.SelectedIndex)
            {
                case 0: return KaraokeEffect.Sweep;
                case 1: return KaraokeEffect.Fade;
                default: return KaraokeEffect.Clip;
            }
        }

        /// <summary>倒计时图案（空则回退为 ★；最多 3 个字符）</summary>
        private string ReadCountdownChar()
        {
            string s = txtCountdownChar == null ? "" : txtCountdownChar.Text.Trim();
            if (s.Length == 0) s = "★";
            if (s.Length > 3) s = s.Substring(0, 3);
            return s;
        }

        private void CmbEffect_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            UpdateEffectHint();
        }

        /// <summary>特效下拉旁的说明文字（选"扫过"时提示预览端可能不显示该效果）</summary>
        private void UpdateEffectHint()
        {
            if (txtEffectHint == null) return;
            switch (ReadEffect())
            {
                case KaraokeEffect.Sweep:
                    txtEffectHint.Text = "扫过：金色从左往右刷过；预览可能不显示，以导出结果为准";
                    break;
                case KaraokeEffect.Fade:
                    txtEffectHint.Text = "渐变：每个字在自己演唱时长内由白渐金";
                    break;
                default:
                    txtEffectHint.Text = "跳过：唱到的字整字瞬间变金（预览与导出一致）";
                    break;
            }
        }

        /// <summary>选择倒计时图案颜色</summary>
        private void BtnCountdownColor_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.ColorDialog dlg = new WinForms.ColorDialog())
            {
                dlg.Color = _countdownColor;
                dlg.FullOpen = true;
                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    _countdownColor = dlg.Color;
                    UpdateColorButton(btnCountdownColor, _countdownColor, "倒计时");
                }
            }
        }

        // ---------------- 字幕样式预设（只管双排歌词这套样式，与输出/水印无关） ----------------

        /// <summary>程序填充预设下拉时置 true，避免触发「选中即套用」</summary>
        private bool _presetSync;

        /// <summary>重新扫描 presets 目录填下拉；selectName 非空则选中同名预设（只选中，不套用）</summary>
        private void ReloadPresets(string selectName)
        {
            if (cmbPreset == null) return;
            _presetSync = true;
            try
            {
                cmbPreset.Items.Clear();
                System.Collections.Generic.List<StylePreset> list = StylePreset.LoadAll();
                int sel = -1;
                for (int i = 0; i < list.Count; i++)
                {
                    cmbPreset.Items.Add(list[i]);
                    if (!string.IsNullOrEmpty(selectName) &&
                        string.Equals(list[i].Name, selectName, StringComparison.CurrentCultureIgnoreCase))
                        sel = i;
                }
                cmbPreset.SelectedIndex = sel;
            }
            finally { _presetSync = false; }
            UpdatePresetButtons();
        }

        private void UpdatePresetButtons()
        {
            bool has = cmbPreset != null && cmbPreset.SelectedItem is StylePreset;
            if (btnPresetSave != null) btnPresetSave.IsEnabled = has;
            if (btnPresetDel != null) btnPresetDel.IsEnabled = has;
        }

        private StylePreset SelectedPreset()
        {
            return cmbPreset == null ? null : cmbPreset.SelectedItem as StylePreset;
        }

        /// <summary>在下拉里选一个预设 → 立刻套用到界面（并记住下次启动用它）</summary>
        private void CmbPreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdatePresetButtons();
            if (_presetSync) return;
            StylePreset p = SelectedPreset();
            if (p == null) return;
            ApplyPreset(p);
            AppPrefs.Set("style.preset", p.Name);
            txtStatus.Text = "已套用样式预设：" + p.Name + "（字号/颜色/字体/特效/片头/倒计时）";
        }

        /// <summary>把预设套到界面控件上（不碰歌词偏移、片头作者内容、水印、输出设置）</summary>
        private void ApplyPreset(StylePreset p)
        {
            if (p == null) return;

            if (sldFont != null)
                sldFont.Value = Math.Max(sldFont.Minimum, Math.Min(sldFont.Maximum, p.FontSize));

            _textColor = ColorFromRgb(p.TextColor);
            _karaokeColor = ColorFromRgb(p.KaraokeColor);
            _titleColor = ColorFromRgb(p.TitleColor);
            _countdownColor = ColorFromRgb(p.CountdownColor);
            UpdateColorButton(btnTextColor, _textColor, "未唱");
            UpdateColorButton(btnKaraokeColor, _karaokeColor, "已唱");
            UpdateColorButton(btnTitleColor, _titleColor, "歌名");
            UpdateColorButton(btnCountdownColor, _countdownColor, "倒计时");

            if (sldTitleFont != null)
                sldTitleFont.Value = Math.Max(sldTitleFont.Minimum, Math.Min(sldTitleFont.Maximum, p.TitleFontSize));
            if (sldIntroPos != null)
                sldIntroPos.Value = Math.Max(sldIntroPos.Minimum, Math.Min(sldIntroPos.Maximum, p.IntroBottomPercent));
            if (cmbEffect != null)
                cmbEffect.SelectedIndex = Math.Max(0, Math.Min(2, p.Effect));
            if (chkCountdown != null) chkCountdown.IsChecked = p.Countdown;
            if (txtCountdownChar != null)
                txtCountdownChar.Text = string.IsNullOrEmpty(p.CountdownChar) ? "★" : p.CountdownChar;
            if (chkInfo != null) chkInfo.IsChecked = p.ShowInfo;   // 会触发 ChkInfo_CheckedChanged

            bool fontOk = SelectFontByName(p.FontName);
            bool titleOk = SelectTitleFontByName(p.TitleFontName);
            if (!fontOk)
                txtStatus.Text = "预设已套用，但字体「" + p.FontName + "」没找到（可能在别的机器上），正文字体保持原样";
            else if (!titleOk)
                txtStatus.Text = "预设已套用，但歌名字体「" + p.TitleFontName + "」没找到，歌名保持原样";

            RefreshPreviewAfterStyleChange();
        }

        /// <summary>把当前界面上的样式收集成一个预设对象</summary>
        private StylePreset CollectPreset(string name)
        {
            StylePreset p = new StylePreset();
            p.Name = name;
            p.FontName = CurrentFontName();
            p.FontSize = sldFont == null ? 90 : (int)Math.Round(sldFont.Value);
            p.TextColor = RgbOf(_textColor);
            p.KaraokeColor = RgbOf(_karaokeColor);
            p.TitleFontName = CurrentTitleFontName();
            p.TitleFontSize = ReadTitleFontSize();
            p.TitleColor = RgbOf(_titleColor);
            p.IntroBottomPercent = (int)Math.Round(ReadIntroBottomRatio() * 100.0);
            p.Effect = cmbEffect == null ? 0 : Math.Max(0, Math.Min(2, cmbEffect.SelectedIndex));
            p.ShowInfo = chkInfo == null || chkInfo.IsChecked == true;
            p.Countdown = chkCountdown != null && chkCountdown.IsChecked == true;
            p.CountdownChar = ReadCountdownChar();
            p.CountdownColor = RgbOf(_countdownColor);
            return p;
        }

        /// <summary>保存当前样式到指定名字（同名覆盖由调用方确认）</summary>
        private bool SavePresetNamed(string name)
        {
            try
            {
                StylePreset p = CollectPreset(name);
                p.Save(StylePreset.PathOf(name));
                ReloadPresets(name);
                AppPrefs.Set("style.preset", name);
                txtStatus.Text = "样式已保存为预设：" + name + "（" + StylePreset.PresetDir + "）";
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存预设失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        /// <summary>「保存」：覆盖写回选中的预设</summary>
        private void BtnPresetSave_Click(object sender, RoutedEventArgs e)
        {
            StylePreset cur = SelectedPreset();
            if (cur == null) { BtnPresetSaveAs_Click(sender, e); return; }
            SavePresetNamed(cur.Name);
        }

        /// <summary>「另存为…」：输入名字存成新的一套</summary>
        private void BtnPresetSaveAs_Click(object sender, RoutedEventArgs e)
        {
            StylePreset cur = SelectedPreset();
            string def = cur != null ? cur.Name + " 副本" : "我的样式";
            // 默认名字撞车就自动往后编号，省得手打
            if (File.Exists(StylePreset.PathOf(def)))
            {
                for (int n = 2; n < 100; n++)
                {
                    string cand = def + " " + n;
                    if (!File.Exists(StylePreset.PathOf(cand))) { def = cand; break; }
                }
            }
            TextInputWindow dlg = new TextInputWindow(this, "另存为样式预设",
                "给这套样式起个名字（保存到 presets 目录，一个名字一个文件，可以存多套）：", def);
            if (dlg.ShowDialog() != true) return;
            string name = dlg.Value;
            if (name.Length == 0)
            {
                MessageBox.Show(this, "名字不能为空。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string path = StylePreset.PathOf(name);
            if (File.Exists(path))
            {
                if (MessageBox.Show(this, "已存在同名预设「" + name + "」，覆盖它？", "确认",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
            }
            SavePresetNamed(name);
        }

        /// <summary>「删除」：删掉选中的预设文件</summary>
        private void BtnPresetDelete_Click(object sender, RoutedEventArgs e)
        {
            StylePreset cur = SelectedPreset();
            if (cur == null) return;
            if (MessageBox.Show(this, "删除样式预设「" + cur.Name + "」？只删这个配置文件，歌词和视频不受影响。",
                    "确认删除", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            try
            {
                File.Delete(StylePreset.PathOf(cur.Name));
                ReloadPresets(null);
                txtStatus.Text = "已删除样式预设：" + cur.Name;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "删除失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>「目录」：打开 presets 目录（预设是纯文本，可以手改）</summary>
        private void BtnPresetDir_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = StylePreset.PresetDir;
                Directory.CreateDirectory(dir);
                OpenFolder(dir);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开目录失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>按族名在正文字体下拉里选中（找不到返回 false，字体保持原样）</summary>
        private bool SelectFontByName(string family)
        {
            if (string.IsNullOrEmpty(family)) return true;
            if (cmbFont == null) return false;
            for (int i = 0; i < cmbFont.Items.Count; i++)
            {
                FontEntry fe = cmbFont.Items[i] as FontEntry;
                if (fe != null && string.Equals(fe.FamilyName, family, StringComparison.OrdinalIgnoreCase))
                {
                    cmbFont.SelectedIndex = i;
                    return true;
                }
            }
            return false;
        }

        /// <summary>按族名在歌名字体下拉里选中（空 = 跟随正文字体，选第一项）</summary>
        private bool SelectTitleFontByName(string family)
        {
            if (cmbTitleFont == null) return false;
            if (string.IsNullOrEmpty(family))
            {
                cmbTitleFont.SelectedIndex = 0;   // 「跟随正文字体」
                return true;
            }
            for (int i = 0; i < cmbTitleFont.Items.Count; i++)
            {
                FontEntry fe = cmbTitleFont.Items[i] as FontEntry;
                if (fe != null && string.Equals(fe.FamilyName, family, StringComparison.OrdinalIgnoreCase))
                {
                    cmbTitleFont.SelectedIndex = i;
                    return true;
                }
            }
            return false;
        }

        /// <summary>样式变了之后：刷新特效说明，并重建预览字幕（没有在预览时什么都不做）</summary>
        private void RefreshPreviewAfterStyleChange()
        {
            UpdateEffectHint();
            if (_lyrics != null && _lyrics.Lines.Count > 0 && _vlc.GetLength() > 0)
                RefreshPreviewSubtitle(_vlc.GetTime(), !_vlc.IsPlaying());
        }

        private static System.Drawing.Color ColorFromRgb(int rgb)
        {
            return System.Drawing.Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        }

        private static int RgbOf(System.Drawing.Color c)
        {
            return (c.R << 16) | (c.G << 8) | c.B;
        }

        // ---------------- 歌词样式自定义 ----------------

        /// <summary>字号滑块变化 → 更新数值显示</summary>
        private void SldFont_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (txtFontVal != null)
            {
                txtFontVal.Text = (int)sldFont.Value + "px";
            }
        }

        /// <summary>滑块与秒数输入框联动标志，避免互相触发形成循环</summary>
        private bool _offsetSync = false;

        /// <summary>歌词整体时间偏移滑块：拖动后同步显示到秒数输入框</summary>
        private void SldOffset_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_offsetSync) return;
            if (txtOffsetSec == null) return;
            _offsetSync = true;
            try
            {
                double sec = sldOffset.Value / 1000.0;
                txtOffsetSec.Text = (sec > 0 ? "+" : "") + sec.ToString("0.0");
            }
            finally { _offsetSync = false; }
        }

        /// <summary>秒数输入框失焦：解析后同步到滑块（超范围时滑块夹取，但导出仍以输入值为准）</summary>
        private void TxtOffsetSec_LostFocus(object sender, RoutedEventArgs e)
        {
            if (_offsetSync) return;
            double sec = ParseOffsetSec();
            _offsetSync = true;
            try
            {
                double ms = sec * 1000.0;
                if (ms < sldOffset.Minimum) ms = sldOffset.Minimum;
                if (ms > sldOffset.Maximum) ms = sldOffset.Maximum;
                sldOffset.Value = ms;
            }
            finally { _offsetSync = false; }
        }

        /// <summary>解析秒数输入框（支持 +/- 与小数），失败返回 0</summary>
        private double ParseOffsetSec()
        {
            if (txtOffsetSec == null) return 0;
            string t = txtOffsetSec.Text.Trim();
            if (t.StartsWith("+")) t = t.Substring(1);
            double sec;
            if (double.TryParse(t, out sec)) return sec;
            return 0;
        }

        /// <summary>读取当前歌词偏移（毫秒）：以秒数输入框为准，取不到则用滑块值</summary>
        private int ReadOffsetMs()
        {
            if (txtOffsetSec != null && txtOffsetSec.Text.Trim().Length > 0)
                return (int)Math.Round(ParseOffsetSec() * 1000.0);
            return (int)Math.Round(sldOffset.Value);
        }

        /// <summary>把偏移毫秒写回工具栏（秒数输入框 + 滑块）；滑块仅作粗调显示，超出范围时夹取</summary>
        private void ApplyOffsetMs(int ms)
        {
            _offsetSync = true;
            try
            {
                if (txtOffsetSec != null)
                {
                    double sec = ms / 1000.0;
                    txtOffsetSec.Text = (sec > 0 ? "+" : "") + sec.ToString("0.00");
                }
                if (sldOffset != null)
                {
                    double v = ms;
                    if (v < sldOffset.Minimum) v = sldOffset.Minimum;
                    if (v > sldOffset.Maximum) v = sldOffset.Maximum;
                    sldOffset.Value = v;
                }
            }
            finally { _offsetSync = false; }
        }

        // ---------------- 标记第一句歌词开唱位置 ----------------

        /// <summary>正文第一句（跳过歌名/词曲等信息行）；全部是信息行时退回第一行</summary>
        private LyricLine FirstSingLine()
        {
            if (_lyrics == null || _lyrics.Lines == null || _lyrics.Lines.Count == 0) return null;
            foreach (LyricLine l in _lyrics.Lines)
            {
                if (!l.IsMeta) return l;
            }
            return _lyrics.Lines[0];
        }

        private void BtnMarkFirst_Click(object sender, RoutedEventArgs e)
        {
            MarkFirstLyric();
        }

        /// <summary>
        /// 标记第一句开唱：不同 MV 版本会删改副歌/加剧情，第一句在音频里的实际开唱点与 KRC 时间轴不一致。
        /// 这里取「当前视频播放位置 - 第一句字幕时间」作为整首歌词偏移，写回工具栏偏移栏；
        /// 点一下即自动暂停，可反复重标，直到第一句对齐。
        /// </summary>
        private void MarkFirstLyric()
        {
            if (_lyrics == null || _lyrics.Lines.Count == 0)
            {
                MessageBox.Show(this, "请先加载歌词文件，再标记第一句开唱位置。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            LyricLine first = FirstSingLine();
            if (first == null)
            {
                MessageBox.Show(this, "歌词里没有可用的正文句子。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            long len = _vlc.GetLength();
            if (len <= 0)
            {
                MessageBox.Show(this, "请先点「加载视频」开始预览，播放/暂停到第一句实际开唱的位置，再点「标记第一句开唱」。",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 1. 先取点击瞬间的位置再暂停：反过来的话暂停本身的耗时会让位置多走 0.1~0.2 秒
            long pos = _vlc.GetTime();
            if (pos < 0) pos = 0;
            if (pos > len) pos = len;
            _vlc.SetPaused(true);

            // 2. 偏移 = 视频实际开唱位置 - 第一句字幕时间（负=歌词提前，正=歌词延后），按 10ms 取整
            int offset = (int)Math.Round((pos - first.Start) / 10.0) * 10;
            ApplyOffsetMs(offset);

            // 3. 只算数、只写回工具栏：不重建字幕、不重载播放器（重载会卡 0.几秒，影响微调手感）
            //    想在画面里看效果时，点「刷新预览」或重新「加载视频」即可
            string preview = first.FullText;
            if (preview.Length > 14) preview = preview.Substring(0, 14) + "…";
            txtOffsetHint.Text = string.Format("第一句「{0}」字幕 {1:0.00}s ↔ 视频 {2:0.00}s　→ 偏移 {3}{4:0.00}s（{3}{5} ms）",
                preview, first.Start / 1000.0, pos / 1000.0,
                offset > 0 ? "+" : "", offset / 1000.0, offset);
            txtStatus.Text = string.Format("已标记第一句开唱，偏移 {0}{1} ms 已写入「歌词偏移」（可直接改秒数微调；看效果点「刷新预览」）",
                offset > 0 ? "+" : "", offset);
        }

        /// <summary>偏移归零（只改数值，不重载播放器）</summary>
        private void BtnOffsetReset_Click(object sender, RoutedEventArgs e)
        {
            ApplyOffsetMs(0);
            txtOffsetHint.Text = "偏移已归零：歌词时间轴与 KRC 完全一致（看效果点「刷新预览」）";
            txtStatus.Text = "歌词偏移已归零。";
        }

        /// <summary>手动刷新预览字幕：按当前偏移重建 ASS，并跳回原位置（会短暂重载播放器）</summary>
        private void BtnRefreshPreview_Click(object sender, RoutedEventArgs e)
        {
            if (_lyrics == null || _lyrics.Lines.Count == 0)
            {
                MessageBox.Show(this, "请先加载歌词文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_vlc.GetLength() <= 0)
            {
                MessageBox.Show(this, "请先点「加载视频」开始预览。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            long pos = _vlc.GetTime();
            RefreshPreviewSubtitle(pos, true);   // 重载后停在原位置，便于逐句核对
            txtStatus.Text = "预览字幕已按当前偏移重建（已停回原位置）。";
        }

        /// <summary>快捷键：F2=标记第一句开唱，Ctrl+0=偏移归零</summary>
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F2)
            {
                MarkFirstLyric();
                e.Handled = true;
            }
            else if ((e.Key == Key.D0 || e.Key == Key.NumPad0) && Keyboard.Modifiers == ModifierKeys.Control)
            {
                BtnOffsetReset_Click(sender, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None)
            {
                // 焦点在输入框里时空格照常打字，不抢
                if (IsTypingFocused()) return;

                // 长按空格会连续触发 KeyDown：300ms 内只认一次，避免暂停/继续来回跳
                // （用 Stopwatch 计时：Environment.TickCount 开机超过 24.8 天会溢出成负数，判断会失效）
                if (_spaceWatch.ElapsedMilliseconds - _lastSpaceToggleMs > 300)
                {
                    _lastSpaceToggleMs = _spaceWatch.ElapsedMilliseconds;
                    TogglePause(true);      // 空格快捷：没加载视频就安静忽略，不弹窗
                }
                e.Handled = true;           // 拦住按钮/复选框的空格默认触发
            }
        }

        /// <summary>片头信息开关：关闭后不显示歌名/词曲/演唱，标题颜色按钮同时禁用</summary>
        private void ChkInfo_CheckedChanged(object sender, RoutedEventArgs e)
        {
            bool on = chkInfo != null && chkInfo.IsChecked == true;
            if (btnTitleColor != null) btnTitleColor.IsEnabled = on;
            if (cmbTitleFont != null) cmbTitleFont.IsEnabled = on;
            if (chkAuthor != null) chkAuthor.IsEnabled = on;
            if (txtAuthor != null) txtAuthor.IsEnabled = on;
            if (sldTitleFont != null) sldTitleFont.IsEnabled = on;
        }

        /// <summary>选择开场标题/词曲信息行颜色</summary>
        private void BtnTitleColor_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.ColorDialog dlg = new WinForms.ColorDialog())
            {
                dlg.Color = _titleColor;
                dlg.FullOpen = true;
                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    _titleColor = dlg.Color;
                    UpdateColorButton(btnTitleColor, _titleColor, "歌名");
                }
            }
        }

        /// <summary>选择未唱部分歌词颜色</summary>
        private void BtnTextColor_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.ColorDialog dlg = new WinForms.ColorDialog())
            {
                dlg.Color = _textColor;
                dlg.FullOpen = true;
                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    _textColor = dlg.Color;
                    UpdateColorButton(btnTextColor, _textColor, "未唱");
                }
            }
        }

        /// <summary>选择卡拉OK已唱部分颜色</summary>
        private void BtnKaraokeColor_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.ColorDialog dlg = new WinForms.ColorDialog())
            {
                dlg.Color = _karaokeColor;
                dlg.FullOpen = true;
                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    _karaokeColor = dlg.Color;
                    UpdateColorButton(btnKaraokeColor, _karaokeColor, "已唱");
                }
            }
        }

        /// <summary>刷新颜色按钮（背景色 + 色值文本 + 提示）</summary>
        private void UpdateColorButton(System.Windows.Controls.Button btn, System.Drawing.Color c, string label)
        {
            btn.Background = new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B));
            // 深色主题下按底色亮度自动选黑/白文字，避免白底白字看不见色值
            btn.Foreground = (c.R + c.G + c.B > 420) ? Brushes.Black : Brushes.White;
            string hex = string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
            btn.Content = hex;
            btn.ToolTip = "点击选择" + label + "歌词颜色（当前 " + hex + "）";
        }

        /// <summary>System.Drawing.Color → ASS 颜色（&amp;H00BBGGRR）</summary>
        private static string ToAssColor(System.Drawing.Color c)
        {
            return string.Format("&H00{0:X2}{1:X2}{2:X2}", c.B, c.G, c.R);
        }

        // ---------------- 文件选择 ----------------

        private void BtnBrowseVideo_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "选择视频文件";
            dlg.Filter = "视频文件|*.mp4;*.mkv;*.avi;*.wmv;*.mov;*.flv;*.m4v|所有文件|*.*";
            LastDir.Apply(dlg, LastDir.Video);      // 默认打开上次选视频的目录
            if (dlg.ShowDialog(this) == true)
            {
                SelectVideoFile(dlg.FileName);
            }
        }

        /// <summary>视频文件后缀（拖入时判断是否接受）</summary>
        private static readonly string[] VideoExts = { ".mp4", ".mkv", ".avi", ".wmv", ".mov", ".flv", ".m4v", ".ts", ".mpg", ".mpeg", ".webm" };
        /// <summary>歌词文件后缀</summary>
        private static readonly string[] LyricExts = { ".krc", ".ksc", ".lyc", ".lrc" };

        private static bool HasExt(string path, string[] exts)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string p = path.ToLowerInvariant();
            for (int i = 0; i < exts.Length; i++)
            {
                if (p.EndsWith(exts[i])) return true;
            }
            return false;
        }

        /// <summary>
        /// 换视频/重新加载前先停掉旧预览：libvlc 的 stop 同步等待解码线程，正在播时直接调会让界面假死，
        /// 所以走后台线程停止（StopNonBlocking），UI 立刻可用。
        /// </summary>
        private void StopPreviewForVideoChange()
        {
            if (_vlc == null) return;
            bool wasLoaded = _vlc.GetLength() > 0;
            _pendingSeekMs = -1;
            _pendingSeekStage = 0;
            try { _vlc.StopNonBlocking(); } catch { }
            if (_ffplayProcess != null)
            {
                try { if (!_ffplayProcess.HasExited) _ffplayProcess.Kill(); } catch { }
                _ffplayProcess = null;
            }
            if (wasLoaded)
            {
                if (slider != null) slider.Value = 0;
                txtTime.Text = "00:00 / 00:00";
                txtStatus.Text = "已停止上一段预览，重新点「加载视频」开始播放。";
            }
        }

        /// <summary>选定视频文件后的统一处理（浏览选择 / 拖入共用）：偏移归零、建议输出名、补歌名歌手</summary>
        private void SelectVideoFile(string path)
        {
            if (!File.Exists(path)) return;
            LastDir.Remember(LastDir.Video, path);       // 记住视频来源目录（与歌词目录分开记）
            StopPreviewForVideoChange();   // 先停掉正在播的旧视频，避免换源时 libvlc 卡死
            txtVideo.Text = path;
            ApplyOffsetMs(0);            // 换歌先归零偏移：上一首微调过的偏移不能带到新视频上
            txtOffsetHint.Text = "已换视频：歌词偏移自动归零（需要再对齐时用「标记第一句开唱」）";
            SuggestOutputPath();
            txtHint.Visibility = Visibility.Collapsed;
            txtTime.Text = "00:00 / 00:00";
            // 歌词已加载但缺歌名/歌手时，用新视频文件名补齐（如 by2-我知道.mp4 → 演唱 by2）
            if (_lyrics != null && _lyrics.Lines.Count > 0)
            {
                _lyrics.FillMissingInfoFromFileName(path);
                UpdateLyricsStatus("");
            }
            RefreshWmFrame();   // 换视频后水印效果预览也跟着换底图
        }

        /// <summary>拖拽进入视频区：只接受视频文件，显示复制光标</summary>
        private void VideoZone_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = HasVideoDrop(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void VideoZone_Drop(object sender, DragEventArgs e)
        {
            string file = FirstDroppedFile(e.Data, VideoExts);
            if (file == null)
            {
                MessageBox.Show(this, "请拖入视频文件（mp4/mkv/avi/mov/flv 等）。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SelectVideoFile(file);
        }

        /// <summary>拖拽进入歌词列表：只接受歌词文件</summary>
        private void LyricZone_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = HasLyricDrop(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void LyricZone_Drop(object sender, DragEventArgs e)
        {
            string file = FirstDroppedFile(e.Data, LyricExts);
            if (file == null)
            {
                MessageBox.Show(this, "请拖入歌词文件（KRC/KSC/LYC/LRC）。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            txtKrc.Text = file;
            LoadLyricsFromFile(file, true);   // 与「浏览…」一致：非逐字时间戳歌词先弹确认
        }

        private static bool HasVideoDrop(IDataObject data)
        {
            return FirstDroppedFile(data, VideoExts) != null;
        }

        private static bool HasLyricDrop(IDataObject data)
        {
            return FirstDroppedFile(data, LyricExts) != null;
        }

        /// <summary>取出拖入文件里第一个匹配后缀的路径（不匹配返回 null）</summary>
        private static string FirstDroppedFile(IDataObject data, string[] exts)
        {
            if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return null;
            string[] files = null;
            try { files = (string[])data.GetData(DataFormats.FileDrop); }
            catch { return null; }
            if (files == null) return null;
            for (int i = 0; i < files.Length; i++)
            {
                if (File.Exists(files[i]) && HasExt(files[i], exts)) return files[i];
            }
            return null;
        }

        private void BtnBrowseKrc_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "选择歌词文件";
            dlg.Filter = "歌词文件 (KRC/KSC/LYC/LRC)|*.krc;*.ksc;*.lyc;*.lrc" +
                         "|酷狗 KRC|*.krc" +
                         "|逐字/明文歌词 (KSC/LYC/LRC)|*.ksc;*.lyc;*.lrc" +
                         "|所有文件|*.*";
            LastDir.Apply(dlg, LastDir.Lyric);      // 默认打开上次选歌词的目录（如 E:\Kugou\Lyric）
            if (dlg.ShowDialog(this) == true)
            {
                LastDir.Remember(LastDir.Lyric, dlg.FileName);
                txtKrc.Text = dlg.FileName;
                LoadLyricsFromFile(dlg.FileName, true);   // 选完直接加载；非逐字时间戳歌词先弹确认
            }
        }

        /// <summary>「另存为」默认文件名：原视频名 + _双排字幕（不带视频时退回「双排字幕」）</summary>
        private string DefaultSaveFileName()
        {
            string ext = chkSoftSub != null && chkSoftSub.IsChecked == true
                ? ".mkv"
                : ((cmbFormat.SelectedIndex % 2 == 1) ? ".mkv" : ".mp4");
            string vid = txtVideo == null ? "" : txtVideo.Text.Trim();
            if (vid.Length > 0 && File.Exists(vid))
                return Path.GetFileNameWithoutExtension(vid) + "_双排字幕" + ext;
            return "双排字幕" + ext;
        }

        private void BtnBrowseOut_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog dlg = new SaveFileDialog();
            dlg.Title = "选择 MV 输出文件";
            dlg.Filter = "MP4 视频|*.mp4|MKV 视频|*.mkv";
            // 默认名用「原视频名_双排字幕」，不再用「我的MV」
            string vid = txtVideo == null ? "" : txtVideo.Text.Trim();
            if (vid.Length > 0 && File.Exists(vid)) dlg.InitialDirectory = Path.GetDirectoryName(vid);
            dlg.FileName = DefaultSaveFileName();
            if (dlg.ShowDialog(this) == true)
            {
                txtOut.Text = dlg.FileName;
            }
        }

        /// <summary>在资源管理器里打开输出文件夹（优先输出文件所在目录，没有则用视频所在目录）</summary>
        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            string outp = txtOut == null ? "" : txtOut.Text.Trim();
            if (outp.Length > 0)
            {
                string d = "";
                try { d = Path.GetDirectoryName(outp); }
                catch { }
                if (!string.IsNullOrEmpty(d) && Directory.Exists(d))
                {
                    OpenFolder(d);
                    return;
                }
            }
            string vid = txtVideo == null ? "" : txtVideo.Text.Trim();
            if (vid.Length > 0)
            {
                string d2 = "";
                try { d2 = Path.GetDirectoryName(vid); }
                catch { }
                if (!string.IsNullOrEmpty(d2) && Directory.Exists(d2))
                {
                    OpenFolder(d2);
                    return;
                }
            }
            MessageBox.Show(this, "还没有可打开的位置：请先选择视频或设置输出文件路径。", "提示",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>用资源管理器打开指定目录</summary>
        private void OpenFolder(string dir)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "explorer.exe";
                psi.Arguments = "\"" + dir + "\"";
                psi.UseShellExecute = false;
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开文件夹失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>根据输入视频自动建议输出文件名（同目录 + 后缀）</summary>
        private void SuggestOutputPath()
        {
            if (string.IsNullOrEmpty(txtVideo.Text) || !File.Exists(txtVideo.Text)) return;
            string dir = Path.GetDirectoryName(txtVideo.Text);
            string name = Path.GetFileNameWithoutExtension(txtVideo.Text);
            string ext = chkSoftSub != null && chkSoftSub.IsChecked == true
                ? ".mkv"
                : ((cmbFormat.SelectedIndex % 2 == 1) ? ".mkv" : ".mp4");
            txtOut.Text = Path.Combine(dir, name + "_双排字幕" + ext);
        }

        // ---------------- 歌词加载 ----------------

        private void BtnLoadLyrics_Click(object sender, RoutedEventArgs e)
        {
            string path = txtKrc == null ? "" : txtKrc.Text.Trim();
            if (path.Length == 0)
            {
                MessageBox.Show(this, "请先选择歌词文件（KRC/KSC/LYC/LRC）。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            LoadLyricsFromFile(path, false);
        }

        /// <summary>
        /// 读取并加载歌词文件：明文（KRC XML / KSC / LYC / LRC）直接解析，加密 KRC 走插件解密。
        /// 不是逐字时间戳歌词时先提示"可能影响精度，是否继续"，用户选"否"则不加载。
        /// quiet=true 时不弹"加载成功"（选择文件后自动加载用）。
        /// </summary>
        private bool LoadLyricsFromFile(string path, bool quiet)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    MessageBox.Show(this, "歌词文件不存在：" + path, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
                LastDir.Remember(LastDir.Lyric, path);   // 拖进来的也记住，下次浏览从这个目录开始

                // 1. 插件在 → 插件解密；插件不在 → 明文则直接加载，加密则提示需要插件
                string plain = KrcDecoderLoader.LoadPlainText(path);
                // 2. 解析
                KrcLyrics parsed = KrcParser.Parse(plain);
                // 3. 非逐字时间戳歌词：只有整句时间，逐字对位精度会下降，先确认是否继续
                bool wordTimed = KrcParser.PlainHasWordTimestamps(plain) || KrcParser.HasWordTimestamps(parsed);
                if (!wordTimed)
                {
                    MessageBoxResult r = MessageBox.Show(this,
                        "该歌词文件不是逐字时间戳歌词（只有整句时间，没有每个字的起止时间）。\n" +
                        "用它生成卡拉OK字幕时，逐字对位精度会下降（近似整句一起变色）。\n\n" +
                        "是否继续加载？",
                        "非逐字时间戳歌词", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (r != MessageBoxResult.Yes)
                    {
                        txtStatus.Text = "已取消加载：该文件不是逐字时间戳歌词。";
                        return false;
                    }
                }

                _lyrics = parsed;
                // 4. 歌名/歌手缺失时用视频文件名补齐（如 by2-我知道.mp4 → 歌名 我知道、演唱 by2）
                _lyrics.FillMissingInfoFromFileName(txtVideo.Text);
                RefreshLyricList();

                string pluginInfo = KrcDecoderLoader.LoadedDllPath;
                if (string.IsNullOrEmpty(pluginInfo)) pluginInfo = "未使用插件（明文加载）";
                UpdateLyricsStatus("　|　插件：" + pluginInfo + (wordTimed ? "" : "　|　非逐字（整句时间）"));

                if (!quiet)
                {
                    MessageBox.Show(this, string.Format("歌词加载成功：{0} 句，{1} 字。\n现在可以播放视频预览歌词效果。",
                        _lyrics.Lines.Count, _lyrics.WordCount),
                        "加载成功", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "歌词加载失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        /// <summary>状态栏：歌曲 / 歌手 / 句数 / 字数（tail 为附加说明）</summary>
        private void UpdateLyricsStatus(string tail)
        {
            if (txtStatus == null) return;
            if (txtLyricEmpty != null)
                txtLyricEmpty.Visibility = (_lyrics == null || _lyrics.Lines.Count == 0)
                    ? Visibility.Visible : Visibility.Collapsed;
            if (_lyrics == null)
            {
                txtStatus.Text = "未加载歌词";
                return;
            }
            txtStatus.Text = string.Format("歌曲：《{0}》 歌手：{1}　|　歌词 {2} 句 / {3} 字{4}",
                string.IsNullOrEmpty(_lyrics.SongName) ? "未知" : _lyrics.SongName,
                string.IsNullOrEmpty(_lyrics.Artist) ? "未知" : _lyrics.Artist,
                _lyrics.Lines.Count, _lyrics.WordCount,
                tail == null ? "" : tail);
        }

        /// <summary>查看 KRC 解密后的原始明文（不要求先点「加载歌词」，只要 KRC 路径有效即可）</summary>
        private void BtnViewPlain_Click(object sender, RoutedEventArgs e)
        {
            string path = txtKrc == null ? "" : txtKrc.Text.Trim();
            if (path.Length == 0 || !File.Exists(path))
            {
                MessageBox.Show(this, "请先在「歌词文件」处选择存在的歌词文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try
            {
                string plain = KrcDecoderLoader.LoadPlainText(path);
                PlainTextWindow win = new PlainTextWindow(plain, Path.GetFileName(path));
                win.Owner = this;
                win.ShowDialog();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "读取失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>打开歌词编辑窗口：逐行标记标题（信息行）或删除行（手动剔除）</summary>
        private void BtnEditLyrics_Click(object sender, RoutedEventArgs e)
        {
            if (_lyrics == null || _lyrics.Lines.Count == 0)
            {
                MessageBox.Show(this, "请先加载歌词文件，再进行编辑。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            LyricEditorWindow win = new LyricEditorWindow(_lyrics);
            win.Owner = this;
            if (win.ShowDialog() == true)
            {
                UpdateLyricsStatus("　|　（已手动编辑）");
                RefreshLyricList();
                MessageBox.Show(this, "歌词已更新，共 " + _lyrics.Lines.Count + " 行。\n重新点「播放」可预览新标记，或直接「开始合成」按新标记生成字幕。",
                    "已应用", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        // ---------------- 右侧歌词列表（点击跳转 / 焦点随视频） ----------------

        /// <summary>刷新右侧歌词列表（只显示正文歌词，跳过标题/词曲信息行）</summary>
        private void RefreshLyricList()
        {
            if (lstLyrics == null) return;
            _lyricListSync = true;
            try
            {
                lstLyrics.Items.Clear();
                if (_lyrics != null && _lyrics.Lines != null)
                {
                    foreach (LyricLine l in _lyrics.Lines)
                    {
                        if (l.IsMeta) continue;
                        LyricListItem item = new LyricListItem();
                        item.Text = l.FullText;
                        item.Line = l;
                        lstLyrics.Items.Add(item);
                    }
                }
            }
            finally { _lyricListSync = false; }
        }

        /// <summary>点击歌词行 → 视频跳转到该句开唱位置</summary>
        private void LstLyrics_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_lyricListSync) return;
            LyricListItem item = lstLyrics.SelectedItem as LyricListItem;
            if (item == null || item.Line == null) return;
            long len = _vlc.GetLength();
            if (len <= 0) return;
            long target = item.Line.Start + ReadOffsetMs();
            if (target < 0) target = 0;
            if (target > len) target = len;
            _vlc.Seek(target);
            if (!_seeking && len > 0) slider.Value = target * slider.Maximum / len;
        }

        /// <summary>播放位置变化时同步列表焦点（当前句高亮并滚动到可见）</summary>
        private void UpdateLyricListFocus(long pos)
        {
            if (_lyrics == null || lstLyrics == null || lstLyrics.Items.Count == 0) return;
            int lyricPos = (int)(pos - ReadOffsetMs());
            LyricListItem current = null;
            for (int i = 0; i < lstLyrics.Items.Count; i++)
            {
                LyricListItem it = lstLyrics.Items[i] as LyricListItem;
                if (it == null) continue;
                if (it.Line.Start <= lyricPos) current = it;
                else break;
            }
            if (current == null || lstLyrics.SelectedItem == current) return;
            _lyricListSync = true;
            try
            {
                lstLyrics.SelectedItem = current;
                lstLyrics.ScrollIntoView(current);
            }
            finally { _lyricListSync = false; }
        }

        // ---------------- 播放控制（LibVLC 内嵌预览） ----------------

        private void BtnPlay_Click(object sender, RoutedEventArgs e)
        {
            if (_playBusy) return;   // 上一次加载还没完成，忽略重复点击
            if (string.IsNullOrEmpty(txtVideo.Text) || !File.Exists(txtVideo.Text))
            {
                MessageBox.Show(this, "请先选择视频文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!VlcPlayer.IsAvailable())
            {
                MessageBox.Show(this, "未找到播放库：程序目录 libvlc\\libvlc.dll（需含 plugins 子目录）。\n请确认该目录完整。",
                    "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (!_vlc.Initialize())
            {
                MessageBox.Show(this, "LibVLC 初始化失败，请检查程序目录 libvlc\\ 是否完整。",
                    "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _playBusy = true;
            btnPlay.IsEnabled = false;
            try
            {
                // 已加载歌词时生成与合成一致的 ASS 字幕，经 libvlc add_slave 渲染在视频画面内
                // （HwndHost 视频窗口会遮挡 WPF 叠加层，歌词必须走 libvlc 内部的 ASS 渲染）
                string assKey;
                string ass = BuildPreviewAss(out assKey);   // 字幕内容没变时，重复点"加载视频"只从头重播，不重建播放器（避免卡死）

                _pendingSeekMs = -1;
                _vlc.HostHandle = vlcHost.Handle;
                txtHint.Visibility = Visibility.Collapsed;
                txtStatus.Text = "正在加载预览…";
                _vlc.Play(txtVideo.Text, ass, assKey);
            }
            finally
            {
                _playBusy = false;
                btnPlay.IsEnabled = true;
            }
        }

        /// <summary>播放器（新）真正开播后的状态提示（重建是异步的，旧播放器释放完才建新的）</summary>
        private void Vlc_Started()
        {
            txtHint.Visibility = Visibility.Collapsed;
            txtStatus.Text = "内嵌预览中（LibVLC 全格式解码，双排卡拉OK字幕渲染在视频画面内）。";
            // 重建后视频窗口重新挂到宿主上，重新布局一次确保尺寸和预览框一致
            vlcHost.InvalidateVisual();
        }

        /// <summary>探测视频分辨率/时长；同一路径只调用一次 ffprobe（避免反复起进程卡住界面）</summary>
        private bool ProbeVideoCached(string path, out int w, out int h, out double dur)
        {
            if (path == _probePath && _probeW > 0 && _probeH > 0)
            {
                w = _probeW; h = _probeH; dur = _probeDur;
                return true;
            }
            if (!_exporter.ProbeVideo(path, out w, out h, out dur)) return false;
            _probePath = path;
            _probeW = w;
            _probeH = h;
            _probeDur = dur;
            return true;
        }

        /// <summary>
        /// 按当前界面参数生成预览用 ASS 字幕，返回文件路径与内容标识（无歌词/探测失败返回 null）。
        /// 每次写新文件名（preview_序号.ass），避免覆盖 libvlc 可能仍在读取的旧字幕文件。
        /// </summary>
        private string BuildPreviewAss(out string assKey)
        {
            assKey = "";
            if (_lyrics == null || _lyrics.Lines.Count == 0) return null;
            try
            {
                int w, h;
                double dur;
                if (!ProbeVideoCached(txtVideo.Text, out w, out h, out dur)) return null;
                Directory.CreateDirectory(_exporter.TempDir);
                _assSeq++;
                string assPath = Path.Combine(_exporter.TempDir, "preview_" + _assSeq + ".ass");
                string assText = BuildAssText(w, h);
                File.WriteAllText(assPath, assText, new UTF8Encoding(false));
                if (_lastPreviewAssPath != null && _lastPreviewAssPath != assPath)
                {
                    try { File.Delete(_lastPreviewAssPath); } catch { }   // 旧字幕已不被读取时顺手删掉
                }
                _lastPreviewAssPath = assPath;
                assKey = assText.Length + "|" + assText.GetHashCode();
                return assPath;
            }
            catch { return null; }
        }

        /// <summary>按当前界面参数生成 ASS 字幕文本（内嵌预览与 ffplay 外部预览共用，保证效果一致）</summary>
        private string BuildAssText(int width, int height)
        {
            // 歌名/歌手缺失时按视频文件名补齐（先选了视频、后加载歌词的情况也能显示"演唱：xxx"）
            if (_lyrics != null) _lyrics.FillMissingInfoFromFileName(txtVideo == null ? "" : txtVideo.Text.Trim());
            ExportOptions opt = new ExportOptions();
            opt.ShowNextLine = chkDual.IsChecked == true;
            return AssBuilder.Build(_lyrics, width, height, opt.ShowNextLine,
                (int)sldFont.Value, ToAssColor(_textColor), ToAssColor(_karaokeColor),
                ReadOffsetMs(), CurrentFontName(), ReadEffect(),
                chkCountdown.IsChecked == true, ReadCountdownChar(), ToAssColor(_countdownColor),
                ToAssColor(ReadTitleColor()), chkInfo.IsChecked == true, CurrentTitleFontName(), ReadTitleFontSize(),
                ReadAuthorText(), ReadIntroBottomRatio());
        }

        /// <summary>
        /// 改了偏移/样式后刷新预览字幕：libvlc 不支持换字幕源，只能重启整个播放器，
        /// 所以重启后把播放位置跳回 posMs；pauseAfterSeek=true 时到位后再暂停（不会跳回片头）。
        /// </summary>
        private void RefreshPreviewSubtitle(long posMs, bool pauseAfterSeek)
        {
            if (txtVideo == null || string.IsNullOrEmpty(txtVideo.Text)) return;
            if (!VlcPlayer.IsAvailable()) return;
            if (_vlc.GetLength() <= 0) return;   // 还没开始预览，下次点「加载视频」时自动带上新偏移
            string assKey;
            string ass = BuildPreviewAss(out assKey);
            _pendingSeekMs = posMs < 0 ? 0 : posMs;
            _pendingSeekPause = pauseAfterSeek;
            _pendingSeekStage = 0;
            _vlc.Play(txtVideo.Text, ass, assKey);
        }

        /// <summary>重启预览后把位置跳回标记处（libvlc 刚起播时 set_time 可能不生效，分两拍补一次）</summary>
        private void ApplyPendingSeek()
        {
            if (_pendingSeekMs < 0) return;
            if (_vlc.GetLength() <= 0) return;
            if (_pendingSeekStage == 0)
            {
                _vlc.Seek(_pendingSeekMs);
                _pendingSeekStage = 1;
                return;
            }
            long cur = _vlc.GetTime();
            long diff = cur - _pendingSeekMs;
            if (diff < 0) diff = -diff;
            if (diff > 1000 && _pendingSeekStage < 4)
            {
                _vlc.Seek(_pendingSeekMs);
                _pendingSeekStage++;
                return;
            }
            if (_pendingSeekPause) _vlc.SetPaused(true);
            _pendingSeekMs = -1;
            _pendingSeekStage = 0;
        }

        /// <summary>暂停/播放：同一个按钮在"暂停"和"继续播放"之间切换（没加载视频时提示先加载）</summary>
        private void BtnPause_Click(object sender, RoutedEventArgs e)
        {
            TogglePause(false);
        }

        /// <summary>暂停/播放切换（快捷键空格也走这里；silent=true 时没加载视频就不弹窗）</summary>
        private void TogglePause(bool silent)
        {
            if (_vlc == null || _vlc.GetLength() <= 0)
            {
                if (silent) return;
                MessageBox.Show(this, "还没有加载视频，请先点「加载/重载」。", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_vlc.IsPlaying())
            {
                _vlc.SetPaused(true);
                txtStatus.Text = "已暂停（点「暂停/播放」或按空格继续）。";
            }
            else
            {
                _vlc.SetPaused(false);
                txtStatus.Text = "继续播放。";
            }
        }

        /// <summary>焦点是否在能输入文字的控件里（那里空格是正常字符，不能抢）</summary>
        private static bool IsTypingFocused()
        {
            IInputElement f = Keyboard.FocusedElement;
            if (f == null) return false;
            if (f is TextBoxBase) return true;
            if (f is PasswordBox) return true;
            ComboBox cb = f as ComboBox;
            if (cb != null) return cb.IsEditable;   // 只有可手工输入的下拉框才需要留空格
            return false;
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            _vlc.Stop();
            txtTime.Text = "00:00 / 00:00";
            slider.Value = 0;
        }

        /// <summary>外部预览：ffplay 独立窗口（备用，可播所有格式，进度在播放窗口内操作）</summary>
        private void BtnExternal_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtVideo.Text) || !File.Exists(txtVideo.Text))
            {
                MessageBox.Show(this, "请先选择视频文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string ffplay = FindFfplay();
            if (ffplay == null)
            {
                MessageBox.Show(this, "未找到 ffplay.exe。\n请将 ffplay.exe 放入程序目录（与 ffmpeg 同套件的官方构建）。",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            StartFfplayPreview(ffplay);
        }

        /// <summary>查找 ffplay.exe：程序目录（绿色便携，与 ffmpeg 同套件）</summary>
        private static string FindFfplay()
        {
            string ffplay = AppPaths.Combine("ffplay.exe");
            return File.Exists(ffplay) ? ffplay : null;
        }

        /// <summary>
        /// 用 ffplay 预览：ffmpeg 自带解码器可播几乎所有格式（mkv/h265 等），
        /// 已加载歌词时生成与合成一致的 ASS，经 libass 实时渲染双排卡拉OK字幕。
        /// </summary>
        private void StartFfplayPreview(string ffplay)
        {
            try
            {
                string video = txtVideo.Text;
                string args;
                if (_lyrics != null && _lyrics.Lines.Count > 0)
                {
                    int width, height;
                    double dur;
                    if (_exporter.ProbeVideo(video, out width, out height, out dur))
                    {
                        Directory.CreateDirectory(_exporter.TempDir);
                        string assPath = Path.Combine(_exporter.TempDir, "subtitle.ass");
                        File.WriteAllText(assPath, BuildAssText(width, height), new UTF8Encoding(false));
                        FontEntry fe = SelectedFontEntry();
                        _exporter.EnsureFontInTempDir(fe == null ? "" : fe.FilePath);   // 字体放到工作目录供 fontsdir 读取
                        args = "-window_title \"KTV 预览（双排歌词）\" -vf \"subtitles=subtitle.ass:fontsdir=.\" -autoexit \"" + video + "\"";
                    }
                    else
                    {
                        args = "-window_title \"KTV 预览\" -autoexit \"" + video + "\"";
                    }
                }
                else
                {
                    args = "-window_title \"KTV 预览\" -autoexit \"" + video + "\"";
                }

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = ffplay;
                psi.Arguments = args;
                psi.WorkingDirectory = _exporter.TempDir;   // ass= 相对路径在此解析
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                _ffplayProcess = Process.Start(psi);
                txtStatus.Text = "已启动外部预览（ffplay 独立窗口）：全格式解码 + 双排卡拉OK字幕。空格=暂停，进度在播放窗口内拖动，关闭窗口退出。";
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "ffplay 预览启动失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>定时刷新：从 LibVLC 读取播放位置，驱动歌词叠加层与进度条</summary>
        private void Timer_Tick(object sender, EventArgs e)
        {
            ApplyPendingSeek();   // 换字幕重启后把位置跳回标记处

            long len = _vlc.GetLength();
            if (len <= 0) return;

            long pos = _vlc.GetTime();
            if (pos < 0) pos = 0;
            if (pos > len) pos = len;

            txtTime.Text = FormatTime(TimeSpan.FromMilliseconds(pos)) + " / " + FormatTime(TimeSpan.FromMilliseconds(len));

            if (!_seeking)
            {
                slider.Value = pos * slider.Maximum / len;
            }
            UpdateLyricListFocus(pos);
        }

        private static string FormatTime(TimeSpan ts)
        {
            return string.Format("{0:00}:{1:00}", (int)ts.TotalMinutes, ts.Seconds);
        }

        // ---------------- 进度条拖动 ----------------

        private void slider_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            _seeking = true;
        }

        private void slider_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            _seeking = false;
            long len = _vlc.GetLength();
            if (len > 0)
            {
                _vlc.Seek((long)(slider.Value / slider.Maximum * len));
            }
        }

        // ---------------- MV 合成 ----------------

        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            if (_exporting)
            {
                MessageBox.Show(this, "正在合成中，请稍候。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (string.IsNullOrEmpty(txtVideo.Text) || !File.Exists(txtVideo.Text))
            {
                MessageBox.Show(this, "请先选择存在的视频文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_lyrics == null || _lyrics.Lines.Count == 0)
            {
                MessageBox.Show(this, "请先加载歌词文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (string.IsNullOrEmpty(txtOut.Text))
            {
                MessageBox.Show(this, "请设置输出文件路径。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 收集参数（单首导出与批量共用同一套收集逻辑）
            ExportOptions options = BuildExportOptions();
            // 输出容器扩展名同步：内嵌字幕固定 mkv，其余按格式下拉
            string wantExt = options.SoftSubtitleMkv ? ".mkv" : ((cmbFormat.SelectedIndex % 2 == 1) ? ".mkv" : ".mp4");
            if (!txtOut.Text.EndsWith(wantExt, StringComparison.OrdinalIgnoreCase))
            {
                txtOut.Text = Path.ChangeExtension(txtOut.Text, wantExt);
            }
            if (options.WatermarkEnabled && !File.Exists(options.WatermarkPath))
            {
                MessageBox.Show(this, "水印图片不存在：" + options.WatermarkPath + "\n请重新选择，或取消勾选「图片水印」。",
                    "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            options.ContainerExt = wantExt;
            _exporter.FfmpegPath = txtFfmpeg.Text.Trim();
            if (!File.Exists(_exporter.FfmpegPath))
            {
                MessageBox.Show(this, "未找到 ffmpeg：" + _exporter.FfmpegPath + "\n请将 ffmpeg.exe 放入程序目录（与 exe 同目录）。",
                    "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _exporting = true;
            btnExport.IsEnabled = false;
            progress.Value = 0;
            txtStatus.Text = "准备合成...";

            _exporter.ProgressChanged = delegate(int percent, string message)
            {
                Dispatcher.BeginInvoke(new Action(delegate()
                {
                    progress.Value = percent;
                    txtStatus.Text = message;
                }));
            };
            _exporter.Completed = delegate(bool ok, string message)
            {
                Dispatcher.BeginInvoke(new Action(delegate()
                {
                    _exporting = false;
                    btnExport.IsEnabled = true;
                    txtLog.Text = ok ? "合成完成" : "合成失败";
                    MessageBox.Show(this, message, ok ? "完成" : "失败",
                        MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Error);
                }));
            };

            _exporter.Export(txtVideo.Text, _lyrics, txtOut.Text, options);
        }

        /// <summary>右侧歌词列表项：显示文本 + 对应的歌词行</summary>
        private class LyricListItem
        {
            public string Text { get; set; }
            public LyricLine Line { get; set; }
            public override string ToString() { return Text; }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (TaskQueueService.IsRunning)
            {
                int running = 0, waiting = 0;
                for (int i = 0; i < TaskQueueService.Tasks.Count; i++)
                {
                    if (TaskQueueService.Tasks[i].Status == "转换中") running++;
                    else if (TaskQueueService.Tasks[i].Status == "等待中") waiting++;
                }
                string msg = "任务队列还在后台合成：进行中 " + running + " 个、等待 " + waiting + " 个。\n关闭程序会中断这些任务（未完成的输出文件需要重跑）。\n\n仍要关闭？";
                if (MessageBox.Show(this, msg, "任务队列正在运行", MessageBoxButton.OKCancel, MessageBoxImage.Warning)
                    != MessageBoxResult.OK)
                {
                    e.Cancel = true;
                    return;
                }
            }

            TaskQueueService.Changed -= QueueChanged;
            _timer.Stop();
            try { _vlc.Dispose(); } catch { }
            CleanupPreviewAss();
            if (_ffplayProcess != null && !_ffplayProcess.HasExited)
            {
                try { _ffplayProcess.Kill(); } catch { }
                _ffplayProcess = null;
            }
        }
    }
}



