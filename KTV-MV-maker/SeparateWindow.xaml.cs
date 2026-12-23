using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace KTV_MV_maker
{
    /// <summary>
    /// 伴奏分离窗口：选视频（可多选）→ 本地 MDX 模型拆人声 / 伴奏 → 伴奏自动转 AAC（码率可选）
    /// → 与源视频合成双音轨：音轨1 原唱（源文件音轨）/ 音轨2 伴奏。
    /// 任务统一排进「伴奏分离队列」，与字幕队列、一键制作队列互斥（同时只允许一个队列在跑）。
    /// 输出：源文件名_双音轨.mp4。
    /// </summary>
    public partial class SeparateWindow : Window
    {
        private readonly string _ffmpeg;
        private readonly ObservableCollection<string> _files = new ObservableCollection<string>();
        private Action _openQueue;
        private bool _engineReady;
        /// <summary>「立即开始」的单条任务是否正在跑（跑的时候不让再入队 / 再点）</summary>
        private bool _busy;

        public SeparateWindow(string ffmpegPath)
        {
            InitializeComponent();
            _ffmpeg = ffmpegPath;

            ThemePalette.Fill(Resources, ThemePalette.LoadPref());
            Background = (Brush)Resources["Bg"];
            Foreground = (Brush)Resources["Text"];

            lstFiles.ItemsSource = _files;
            _files.CollectionChanged += delegate { UpdateFileHint(); };

            LoadModels();
            txtOutDir.Text = "";
            SelectBitrate(AppPrefs.GetInt(AppPrefs.SepBitrate, 128));
            chkDenoise.IsChecked = AppPrefs.GetBool(AppPrefs.SepDenoise, false);
            // 两个输出选项都要用户勾选才做（默认只分离，不合成、不转码）
            chkMuxVideo.IsChecked = AppPrefs.GetBool(AppPrefs.SepMux, false);
            chkAac.IsChecked = AppPrefs.GetBool(AppPrefs.SepAac, false);
            UpdateOptionsUi();

            string reason;
            _engineReady = SeparatorEngine.IsAvailable(out reason);
            if (!_engineReady)
            {
                txtStatus.Text = "分离引擎未就绪";
                AppendLog(reason);
            }

            TaskQueueService.Changed += QueueChanged;
            Closed += delegate { TaskQueueService.Changed -= QueueChanged; };

            UpdateFileHint();
            RefreshQueueSummary();
        }

        /// <summary>主窗口注册：点「打开分离队列」时由主窗口统一打开队列窗口</summary>
        public void SetQueueOpenCallback(Action cb)
        {
            _openQueue = cb;
        }

        /// <summary>主窗口已经打开了某个视频时，默认把它加进待分离列表</summary>
        public void SetInputFile(string path)
        {
            AddFile(path);
            txtStatus.Text = "已添加：" + Path.GetFileName(path);
        }

        // ---------------- 初始化 ----------------

        private void LoadModels()
        {
            List<SepModelInfo> models = SeparatorEngine.GetModels();
            cmbModel.Items.Clear();
            for (int i = 0; i < models.Count; i++) cmbModel.Items.Add(models[i]);
            if (cmbModel.Items.Count > 0)
            {
                // 优先用上次选过的模型；没有记录就固定推荐 KARA_2（卡拉OK 最优），
                // 不能再「取第一个含 KARA 的」——按文件名排序第一个是旧的 KARA_1，会误选。
                int sel = -1;
                string last = AppPrefs.Get(AppPrefs.SepModel, "");
                if (!string.IsNullOrEmpty(last))
                {
                    for (int i = 0; i < models.Count; i++)
                        if (string.Equals(models[i].FileName, last, StringComparison.OrdinalIgnoreCase)) { sel = i; break; }
                }
                if (sel < 0)
                {
                    for (int i = 0; i < models.Count; i++)
                        if (string.Equals(models[i].FileName, "UVR_MDXNET_KARA_2.onnx", StringComparison.OrdinalIgnoreCase)) { sel = i; break; }
                }
                if (sel < 0)
                {
                    for (int i = 0; i < models.Count; i++)
                        if (models[i].FileName.IndexOf("KARA_2", StringComparison.OrdinalIgnoreCase) >= 0) { sel = i; break; }
                }
                if (sel < 0) sel = 0;
                cmbModel.SelectedIndex = sel;
                txtModelHint.Text = "共 " + cmbModel.Items.Count + " 个模型";
            }
            else
            {
                txtModelHint.Text = "未找到模型";
            }
        }

        private void SelectBitrate(int kbps)
        {
            for (int i = 0; i < cmbBitrate.Items.Count; i++)
            {
                var item = cmbBitrate.Items[i] as ComboBoxItem;
                if (item == null || item.Tag == null) continue;
                int v;
                if (int.TryParse(item.Tag.ToString(), out v) && v == kbps) { cmbBitrate.SelectedIndex = i; return; }
            }
            cmbBitrate.SelectedIndex = 2;   // 128
        }

        /// <summary>当前下拉里选的伴奏码率（kbps）</summary>
        private int Bitrate()
        {
            var item = cmbBitrate.SelectedItem as ComboBoxItem;
            int n = 128;
            if (item != null && item.Tag != null) int.TryParse(item.Tag.ToString(), out n);
            return n < 32 ? 128 : n;
        }

        private void AppendLog(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { AppendLog(line); }));
                return;
            }
            string t = DateTime.Now.ToString("HH:mm:ss");
            txtLog.AppendText("[" + t + "] " + line + "\r\n");
            txtLog.ScrollToEnd();
        }

        // ---------------- 文件列表 ----------------

        private void BtnAddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog();
            dlg.Title = "选择要分离的视频或音频（可多选）";
            dlg.Multiselect = true;
            dlg.Filter = "视频/音频 (*.mp4;*.mkv;*.avi;*.mov;*.flv;*.wmv;*.ts;*.mp3;*.wav;*.flac;*.m4a;*.aac)"
                       + "|*.mp4;*.mkv;*.avi;*.mov;*.flv;*.wmv;*.ts;*.webm;*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg"
                       + "|视频 (*.mp4;*.mkv;*.avi;*.mov)|*.mp4;*.mkv;*.avi;*.mov|音频 (*.mp3;*.wav;*.flac;*.m4a)|*.mp3;*.wav;*.flac;*.m4a|所有文件 (*.*)|*.*";
            if (dlg.ShowDialog(this) != true) return;
            for (int i = 0; i < dlg.FileNames.Length; i++) AddFile(dlg.FileNames[i]);
            if (dlg.FileNames.Length > 0)
                txtStatus.Text = "已添加 " + dlg.FileNames.Length + " 个文件，点「加入分离队列」开始";
        }

        private void BtnRemoveFiles_Click(object sender, RoutedEventArgs e)
        {
            if (lstFiles.SelectedItems.Count == 0) { MessageBox.Show(this, "先在列表里选中要移除的文件。", "提示"); return; }
            var sel = new List<string>();
            for (int i = 0; i < lstFiles.SelectedItems.Count; i++) sel.Add((string)lstFiles.SelectedItems[i]);
            for (int i = 0; i < sel.Count; i++) _files.Remove(sel[i]);
        }

        private void BtnClearFiles_Click(object sender, RoutedEventArgs e)
        {
            _files.Clear();
            txtStatus.Text = "列表已清空";
        }

        private void AddFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            if (!SeparatorEngine.IsVideo(path) && !SeparatorEngine.IsAudio(path))
            {
                AppendLog("跳过不认识的文件类型：" + Path.GetFileName(path));
                return;
            }
            for (int i = 0; i < _files.Count; i++)
                if (string.Equals(_files[i], path, StringComparison.OrdinalIgnoreCase)) return;   // 已在列表里

            _files.Add(path);
            AppendLog("已添加：" + Path.GetFileName(path));
            if (string.IsNullOrEmpty(txtOutDir.Text.Trim()))
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) txtOutDir.Text = dir;
            }
            UpdateFileHint();
        }

        private void UpdateFileHint()
        {
            txtFileHint.Text = _files.Count == 0
                ? "待分离文件：单个文件可直接「立即开始」，多个文件「加入分离队列」按顺序处理"
                : (_files.Count == 1
                    ? "待分离文件：共 1 个（可直接「立即开始」，不用进队列）"
                    : "待分离文件：共 " + _files.Count + " 个（多个文件请「加入分离队列」）");
            // 空列表时在列表区显示"拖到这里"的提示
            if (txtDropHint != null)
                txtDropHint.Visibility = _files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateButtons();
        }

        // ---------------- 拖入文件 ----------------

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        /// <summary>拖入文件或文件夹：整文件夹只取第一层，视频与音频都收</summary>
        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            string[] items = (string[])e.Data.GetData(DataFormats.FileDrop);
            int before = _files.Count;
            for (int i = 0; i < items.Length; i++)
            {
                string p = items[i];
                if (Directory.Exists(p))
                {
                    string[] fs;
                    try { fs = Directory.GetFiles(p); } catch { continue; }
                    for (int j = 0; j < fs.Length; j++) AddFile(fs[j]);
                }
                else AddFile(p);
            }
            int added = _files.Count - before;
            if (added > 0)
            {
                txtStatus.Text = "已拖入 " + added + " 个文件"
                    + (_files.Count == 1 ? "，单个文件可直接「立即开始」" : "，多个文件请「加入分离队列」");
            }
            else
            {
                txtStatus.Text = "没有可用文件：支持 mp4/mkv/avi/mov/flv/wmv/ts/webm 与 mp3/wav/flac/m4a/aac/ogg";
            }
            UpdateFileHint();
            e.Handled = true;
        }

        /// <summary>按钮可用性：立即开始只对单个文件开放；有任务在跑时禁止再开</summary>
        private void UpdateButtons()
        {
            bool running = TaskQueueService.IsRunning;
            if (btnStartNow != null)
            {
                btnStartNow.IsEnabled = _engineReady && !_busy && _files.Count == 1 && !running;
                btnStartNow.ToolTip = _files.Count > 1
                    ? "只有一个文件时才用立即开始；多个文件请「加入分离队列」"
                    : (running
                        ? "其它队列工作中：" + TaskQueueService.KindName(TaskQueueService.RunningKind) + "正在运行，等它结束"
                        : "只有一个文件时直接开跑，不进队列");
            }
            if (btnAddQueue != null)
                btnAddQueue.IsEnabled = _engineReady && !_busy && _files.Count > 0;
        }

        // ---------------- 输出目录 / 码率 ----------------

        private void BtnBrowseOut_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog();
            dlg.Description = "选择输出目录（留空则输出到源文件同目录）";
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) txtOutDir.Text = dlg.SelectedPath;
        }

        /// <summary>打开输出目录（没填就用第一个文件所在目录）</summary>
        private void BtnOpenOutDir_Click(object sender, RoutedEventArgs e)
        {
            string dir = txtOutDir.Text.Trim();
            if (dir.Length == 0 && _files.Count > 0) dir = Path.GetDirectoryName(_files[0]);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                MessageBox.Show(this, "还没有输出目录：先添加文件，或点「选择…」指定目录。", "提示");
                return;
            }
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }

        private void CmbBitrate_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (txtBitrateHint == null) return;
            if (IsLoaded) AppPrefs.SetInt(AppPrefs.SepBitrate, Bitrate());
            UpdateOptionsUi();
        }

        private void ChkDenoise_Click(object sender, RoutedEventArgs e)
        {
            AppPrefs.SetBool(AppPrefs.SepDenoise, chkDenoise.IsChecked == true);
        }

        private void ChkMuxVideo_Click(object sender, RoutedEventArgs e)
        {
            UpdateOptionsUi();
            AppPrefs.SetBool(AppPrefs.SepMux, chkMuxVideo.IsChecked == true);
        }

        private void ChkAac_Click(object sender, RoutedEventArgs e)
        {
            UpdateOptionsUi();
            AppPrefs.SetBool(AppPrefs.SepAac, chkAac.IsChecked == true);
        }

        /// <summary>没勾「合成双音轨」时 AAC 转码和码率都不可用；输出说明跟着选项变</summary>
        private void UpdateOptionsUi()
        {
            bool mux = chkMuxVideo != null && chkMuxVideo.IsChecked == true;
            bool aac = chkAac != null && chkAac.IsChecked == true && mux;

            if (chkAac != null) chkAac.IsEnabled = mux;
            if (cmbBitrate != null) cmbBitrate.IsEnabled = mux && aac;
            if (txtBitrateHint != null) txtBitrateHint.Text = (mux && aac) ? "伴奏按此码率转 AAC" : "不单独转码";

            if (txtOutHint != null)
            {
                if (!mux)
                    txtOutHint.Text = "输出：源文件名_Instrumental.wav / _Vocals.wav（只分离伴奏，不合成视频、不转码）";
                else if (aac)
                    txtOutHint.Text = "输出：源文件名_双音轨.mp4 · 音轨1 原唱（取自源文件）· 音轨2 伴奏（转 AAC " + Bitrate() + " kbps）";
                else
                    txtOutHint.Text = "输出：源文件名_双音轨.mp4 · 音轨1 原唱（取自源文件）· 音轨2 伴奏（不单独转码，封装时直接编码）";
            }
        }

        // ---------------- 立即开始（单个文件，不进队列） ----------------

        /// <summary>单个文件：直接在本窗口跑完，不走队列（多个文件仍走队列）</summary>
        private void BtnStartNow_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_files.Count == 0)
            {
                MessageBox.Show(this, "先添加要分离的文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_files.Count > 1)
            {
                MessageBox.Show(this, "列表里有 " + _files.Count + " 个文件，请用「加入分离队列」按顺序处理；\n"
                                    + "「立即开始」只在单个文件时使用。", "提示",
                                MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var model = cmbModel.SelectedItem as SepModelInfo;
            if (model == null || !_engineReady)
            {
                MessageBox.Show(this, "分离引擎或模型未就绪，请检查 plugins\\separator。", "提示",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (TaskQueueService.IsRunning)
            {
                MessageBox.Show(this, "其它队列工作中：" + TaskQueueService.KindName(TaskQueueService.RunningKind)
                                    + "正在运行。\n同时只允许一个任务在跑（避免 CPU 打满），等它结束后再开始。",
                                "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string input = _files[0];
            if (!File.Exists(input))
            {
                MessageBox.Show(this, "文件不存在：" + input, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int bitrate = Bitrate();
            bool denoise = chkDenoise.IsChecked == true;
            bool mux = chkMuxVideo.IsChecked == true;
            bool aac = mux && chkAac.IsChecked == true;

            string outPath = BuildPlainOutPath(input, mux);
            if (File.Exists(outPath))
            {
                if (MessageBox.Show(this, "输出文件已存在，会被覆盖：\n" + outPath + "\n\n继续？", "确认",
                                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                    return;
            }

            AppPrefs.SetAll(AppPrefs.SepModel, model.FileName,
                            AppPrefs.SepBitrate, bitrate.ToString(),
                            AppPrefs.SepDenoise, denoise ? "1" : "0",
                            AppPrefs.SepMux, mux ? "1" : "0",
                            AppPrefs.SepAac, aac ? "1" : "0");

            StartImmediate(input, outPath, model.FileName, bitrate, denoise, mux, aac);
        }

        /// <summary>后台跑一条分离任务，进度写回本窗口（不经过队列）</summary>
        private void StartImmediate(string input, string outPath, string model, int bitrate,
                                    bool denoise, bool mux, bool aac)
        {
            _busy = true;
            UpdateButtons();
            pbJob.Visibility = Visibility.Visible;
            pbJob.Value = 0;
            txtStatus.Text = "正在分离…（单个文件直接执行，不进队列）";
            AppendLog("立即开始：" + Path.GetFileName(input) + " → " + Path.GetFileName(outPath));

            string jobTmp = Path.Combine(AppPaths.Combine("mv_tmp"), "sep_now_" + DateTime.Now.ToString("HHmmssfff"));

            Thread th = new Thread(delegate()
            {
                string err = "";
                bool ok = false;
                try
                {
                    ok = SepPipeline.Run(_ffmpeg, input, outPath, model, bitrate, denoise, false, mux, aac, jobTmp,
                        delegate(int p, string t)
                        {
                            Ui(delegate
                            {
                                if (p > pbJob.Value) pbJob.Value = p;
                                txtStatus.Text = t;
                            });
                        }, out err);
                }
                catch (Exception ex) { err = ex.Message; }

                Ui(delegate
                {
                    _busy = false;
                    pbJob.Visibility = Visibility.Collapsed;
                    if (ok)
                    {
                        txtStatus.Text = "已完成：" + Path.GetFileName(outPath);
                        AppendLog("完成：" + Path.GetFileName(outPath));
                        _files.Remove(input);
                    }
                    else
                    {
                        txtStatus.Text = "失败：" + err;
                        AppendLog("失败：" + err);
                    }
                    UpdateFileHint();     // 内部会刷新按钮状态
                });
            });
            th.IsBackground = true;
            th.Start();
        }

        private void Ui(Action a)
        {
            if (!Dispatcher.CheckAccess()) Dispatcher.BeginInvoke(a);
            else a();
        }

        // ---------------- 加入队列 ----------------

        /// <summary>
        /// 输出路径：勾了「合成双音轨」→ 源文件名_双音轨.mp4（音频源 .m4a，重名自动加 (1)(2)…）；
        /// 否则 → 源文件名_Instrumental.wav（伴奏/人声两个 wav 一起写到这个目录）。
        /// </summary>
        private string BuildOutPath(string input, bool mux)
        {
            string dir = txtOutDir.Text.Trim();
            if (dir.Length == 0) dir = Path.GetDirectoryName(input);
            if (string.IsNullOrEmpty(dir)) dir = AppPaths.BaseDir;
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); }
            catch { }

            string baseName = Path.GetFileNameWithoutExtension(input);
            if (!mux) return Path.Combine(dir, baseName + "_Instrumental.wav");

            string ext = SeparatorEngine.IsVideo(input) ? ".mp4" : ".m4a";
            string p = Path.Combine(dir, baseName + "_双音轨" + ext);
            for (int i = 1; File.Exists(p) && i < 1000; i++)
                p = Path.Combine(dir, baseName + "_双音轨(" + i + ")" + ext);
            return p;
        }

        /// <summary>同上，但不自动改名（「立即开始」会先问要不要覆盖，路径保持干净）</summary>
        private string BuildPlainOutPath(string input, bool mux)
        {
            string dir = txtOutDir.Text.Trim();
            if (dir.Length == 0) dir = Path.GetDirectoryName(input);
            if (string.IsNullOrEmpty(dir)) dir = AppPaths.BaseDir;
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); }
            catch { }

            string baseName = Path.GetFileNameWithoutExtension(input);
            if (!mux) return Path.Combine(dir, baseName + "_Instrumental.wav");
            string ext = SeparatorEngine.IsVideo(input) ? ".mp4" : ".m4a";
            return Path.Combine(dir, baseName + "_双音轨" + ext);
        }

        private void BtnAddQueue_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                MessageBox.Show(this, "正在分离当前文件，等它跑完再把其它文件加入队列。", "提示",
                                MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_files.Count == 0)
            {
                MessageBox.Show(this, "先添加要分离的文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var model = cmbModel.SelectedItem as SepModelInfo;
            if (model == null)
            {
                MessageBox.Show(this, "没有可用的分离模型，请检查 plugins\\separator\\models 目录。", "提示",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!_engineReady)
            {
                MessageBox.Show(this, "分离引擎未就绪，请检查 plugins\\separator。", "提示",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int bitrate = Bitrate();
            bool denoise = chkDenoise.IsChecked == true;
            bool mux = chkMuxVideo.IsChecked == true;
            bool aac = mux && chkAac.IsChecked == true;
            AppPrefs.SetAll(AppPrefs.SepModel, model.FileName,
                            AppPrefs.SepBitrate, bitrate.ToString(),
                            AppPrefs.SepDenoise, denoise ? "1" : "0",
                            AppPrefs.SepMux, mux ? "1" : "0",
                            AppPrefs.SepAac, aac ? "1" : "0");

            int added = 0;
            for (int i = 0; i < _files.Count; i++)
            {
                string input = _files[i];
                if (!File.Exists(input)) { AppendLog("文件不存在，已跳过：" + input); continue; }
                string outPath = BuildOutPath(input, mux);
                TaskQueueService.AddSeparation(input, outPath, model.FileName, bitrate, denoise, false, mux, aac);
                added++;
                AppendLog("已加入队列：" + Path.GetFileName(input) + " → " + Path.GetFileName(outPath));
            }
            _files.Clear();

            if (added == 0)
            {
                txtStatus.Text = "没有可加入的文件";
                return;
            }

            string what = mux ? "（合成双音轨）" : "（只分离伴奏）";
            // 只入队，不自动开始：并行数、开跑时机都由用户在「分离队列」里决定
            if (TaskQueueService.IsRunning && TaskQueueService.RunningKind != TaskKind.Separation)
            {
                string other = TaskQueueService.KindName(TaskQueueService.RunningKind);
                txtStatus.Text = "已加入伴奏分离队列 " + added + " 个" + what + "；" + other + "工作中，等它结束后到队列里手动开始";
            }
            else
            {
                txtStatus.Text = "已加入伴奏分离队列 " + added + " 个" + what + "，到「分离队列」里选并行数后点开始";
            }
            RefreshQueueSummary();
            // 不自动开始：把队列窗口叫出来，用户自己选并行数、点「开始执行」
            if (_openQueue != null) _openQueue();
        }

        private void BtnOpenQueue_Click(object sender, RoutedEventArgs e)
        {
            if (_openQueue != null) _openQueue();
            else MessageBox.Show(this, "请从主界面打开「伴奏分离队列」。", "提示");
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) { Close(); }

        // ---------------- 队列状态 ----------------

        private void QueueChanged(object sender, EventArgs e)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { QueueChanged(sender, e); }));
                return;
            }
            RefreshQueueSummary();
        }

        private void RefreshQueueSummary()
        {
            if (txtQueueHint == null) return;
            int total = 0, waiting = 0, running = 0, done = 0, failed = 0;
            for (int i = 0; i < TaskQueueService.Tasks.Count; i++)
            {
                MvTask t = TaskQueueService.Tasks[i];
                if (t.Kind != TaskKind.Separation) continue;
                total++;
                if (t.Status == "等待中") waiting++;
                else if (t.Status == "转换中") running++;
                else if (t.Status == "已完成") done++;
                else if (t.Status == "失败") failed++;
            }
            if (total == 0)
            {
                txtQueueHint.Text = "伴奏分离队列：暂无任务";
                UpdateButtons();
                return;
            }
            string s = "伴奏分离队列：共 " + total + " 个";
            if (waiting > 0) s += " · 等待 " + waiting;
            if (running > 0) s += " · 进行中 " + running;
            if (done > 0) s += " · 已完成 " + done;
            if (failed > 0) s += " · 失败 " + failed;
            if (TaskQueueService.IsRunning && TaskQueueService.RunningKind != TaskKind.Separation)
                s += "　（" + TaskQueueService.KindName(TaskQueueService.RunningKind) + "工作中，本队列需等它结束）";
            txtQueueHint.Text = s;
            UpdateButtons();
        }
    }
}