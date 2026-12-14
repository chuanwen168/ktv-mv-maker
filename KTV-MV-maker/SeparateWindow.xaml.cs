using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace KTV_MV_maker
{
    /// <summary>
    /// 伴奏分离窗口：选视频/音频 → 本地 MDX 模型拆成人声 + 伴奏，
    /// 可选把伴奏合成回原视频音轨，直接载入主窗口继续做字幕。
    /// </summary>
    public partial class SeparateWindow : Window
    {
        private readonly string _ffmpeg;
        private Action<string> _loadVideoCallback;    // 把结果视频送回主窗口

        private volatile bool _running;
        private SepJob _job;
        private string _outInst = "";
        private string _outVoc = "";
        private string _outVideo = "";

        public SeparateWindow(string ffmpegPath)
        {
            InitializeComponent();
            _ffmpeg = ffmpegPath;

            ThemePalette.Fill(Resources, ThemePalette.LoadPref());
            Background = (Brush)Resources["Bg"];
            Foreground = (Brush)Resources["Text"];

            LoadModels();
            txtOutDir.Text = "";

            string reason;
            if (!SeparatorEngine.IsAvailable(out reason))
            {
                btnStart.IsEnabled = false;
                txtStatus.Text = "分离引擎未就绪";
                AppendLog(reason);
            }
        }

        /// <summary>主窗口注册：把分离出的伴奏版视频载入预览</summary>
        public void SetLoadVideoCallback(Action<string> cb)
        {
            _loadVideoCallback = cb;
        }

        /// <summary>主窗口已经打开了某个视频时，默认填进来</summary>
        public void SetInputFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            txtInput.Text = path;
            if (string.IsNullOrEmpty(txtOutDir.Text.Trim())) txtOutDir.Text = Path.GetDirectoryName(path);
            // 「同时生成伴奏版视频」默认不勾：需要时才手动勾上（默认只出两个 wav，省时间）
            txtStatus.Text = "已选择：" + Path.GetFileName(path);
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

        // ---------------- 浏览 ----------------

        private void BtnBrowseInput_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog();
            dlg.Title = "选择要分离的视频或音频";
            dlg.Filter = "视频/音频 (*.mp4;*.mkv;*.avi;*.mov;*.flv;*.wmv;*.ts;*.mp3;*.wav;*.flac;*.m4a;*.aac)"
                       + "|*.mp4;*.mkv;*.avi;*.mov;*.flv;*.wmv;*.ts;*.webm;*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg"
                       + "|视频 (*.mp4;*.mkv;*.avi;*.mov)|*.mp4;*.mkv;*.avi;*.mov|音频 (*.mp3;*.wav;*.flac;*.m4a)|*.mp3;*.wav;*.flac;*.m4a|所有文件 (*.*)|*.*";
            if (dlg.ShowDialog(this) == true)
            {
                txtInput.Text = dlg.FileName;
                string dir = Path.GetDirectoryName(dlg.FileName);
                if (string.IsNullOrEmpty(txtOutDir.Text.Trim()) && !string.IsNullOrEmpty(dir)) txtOutDir.Text = dir;
                chkMuxVideo.IsEnabled = SeparatorEngine.IsVideo(dlg.FileName);
                if (!SeparatorEngine.IsVideo(dlg.FileName)) chkMuxVideo.IsChecked = false;
                // 视频也不再自动勾「同时生成伴奏版视频」，默认只出两个 wav
                txtStatus.Text = "已选择：" + Path.GetFileName(dlg.FileName);
            }
        }

        private void BtnBrowseOut_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog();
            dlg.Description = "选择分离结果输出目录（留空则输出到源文件同目录）";
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) txtOutDir.Text = dlg.SelectedPath;
        }

        /// <summary>打开输出目录（分离结果都在这里，省得手动找）</summary>
        private void BtnOpenOutDir_Click(object sender, RoutedEventArgs e)
        {
            string dir = OutDir();
            if (string.IsNullOrEmpty(dir))
            {
                MessageBox.Show(this, "还没有输出目录：先选输入文件，或手动点「选择…」指定目录。", "提示");
                return;
            }
            if (!Directory.Exists(dir))
            {
                MessageBox.Show(this, "目录不存在：\n" + dir, "提示");
                return;
            }
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }

        // ---------------- 开始 / 停止 ----------------

        private string OutDir()
        {
            string d = txtOutDir.Text.Trim();
            if (d.Length > 0) return d;
            string inp = txtInput.Text.Trim();
            if (inp.Length > 0) return Path.GetDirectoryName(inp);
            return "";
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_running) return;

            string input = txtInput.Text.Trim();
            if (input.Length == 0 || !File.Exists(input))
            {
                MessageBox.Show(this, "请先选择存在的视频或音频文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var model = cmbModel.SelectedItem as SepModelInfo;
            if (model == null)
            {
                MessageBox.Show(this, "没有可用的分离模型，请检查 plugins\\separator\\models 目录。", "提示",
                                MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string outDir = OutDir();
            if (string.IsNullOrEmpty(outDir))
            {
                MessageBox.Show(this, "请选择输出目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try { if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "输出目录不可用：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            txtLog.Clear();
            _outInst = ""; _outVoc = ""; _outVideo = "";
            txtInst.Text = "—"; txtVoc.Text = "—";
            btnPlayInst.IsEnabled = false; btnPlayVoc.IsEnabled = false; btnLoad.IsEnabled = false;

            _running = true;
            btnStart.IsEnabled = false;
            btnStop.IsEnabled = true;
            progress.Value = 0;
            progress.IsIndeterminate = true;
            txtStatus.Text = "正在分离…（首次加载模型稍慢，可看下方日志）";
            AppendLog("引擎：" + (SeparatorEngine.IsDevMode ? "开发模式（python + sep_engine.py）" : "separator.exe"));
            AppendLog("模型：" + model.FileName + "　输入：" + Path.GetFileName(input));
            AppPrefs.Set(AppPrefs.SepModel, model.FileName);      // 记住这个模型，下次默认就是它

            bool mux = chkMuxVideo.IsChecked == true && SeparatorEngine.IsVideo(input);
            var job = new SepJob(input, model.FileName, outDir, chkDenoise.IsChecked == true);
            _job = job;
            job.Progress += delegate(int done, int total)
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    progress.IsIndeterminate = false;
                    progress.Value = total <= 0 ? 0 : (done * 100.0 / total);
                    txtStatus.Text = "正在分离… " + done + "/" + total + " 段";
                }));
            };
            job.Log += delegate(string line) { AppendLog(line); };

            var th = new Thread(delegate()
            {
                SepJobResult r = job.Run();
                string video = "";
                string err = "";
                if (r.Ok && mux)
                {
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(delegate { txtStatus.Text = "正在合成伴奏版视频…"; }));
                        video = MuxBack(input, r.Instrumental);
                    }
                    catch (Exception ex) { err = "合成伴奏版视频失败：" + ex.Message; }
                }
                Dispatcher.BeginInvoke(new Action(delegate { Finish(r, video, err); }));
            });
            th.IsBackground = true;
            th.Start();
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            if (_job != null) _job.Cancel();
            btnStop.IsEnabled = false;
            txtStatus.Text = "正在停止…";
        }

        private void Finish(SepJobResult r, string video, string muxError)
        {
            _running = false;
            _job = null;
            btnStart.IsEnabled = true;
            btnStop.IsEnabled = false;
            progress.IsIndeterminate = false;

            if (r.Canceled)
            {
                progress.Value = 0;
                txtStatus.Text = "已停止";
                AppendLog("任务已取消");
                return;
            }
            if (!r.Ok)
            {
                progress.Value = 0;
                txtStatus.Text = "分离失败";
                AppendLog("失败：" + r.Error);
                MessageBox.Show(this, "分离失败：\n" + r.Error, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            progress.Value = 100;
            _outInst = r.Instrumental;
            _outVoc = r.Vocals;
            txtInst.Text = r.Instrumental;
            txtVoc.Text = r.Vocals;
            btnPlayInst.IsEnabled = File.Exists(r.Instrumental);
            btnPlayVoc.IsEnabled = File.Exists(r.Vocals);
            AppendLog("完成，用时 " + Math.Round(r.Seconds, 1) + " 秒");

            if (!string.IsNullOrEmpty(muxError)) AppendLog(muxError);

            if (!string.IsNullOrEmpty(video) && File.Exists(video))
            {
                _outVideo = video;
                btnLoad.IsEnabled = _loadVideoCallback != null;
                txtStatus.Text = "完成：伴奏版视频已生成 " + Path.GetFileName(video);
                AppendLog("伴奏版视频：" + video);
            }
            else
            {
                txtStatus.Text = "完成：伴奏 / 人声已保存到 " + Path.GetDirectoryName(r.Instrumental);
            }
        }

        /// <summary>把伴奏换回原视频音轨（视频流直接复制，不重新编码）</summary>
        private string MuxBack(string video, string instrumental)
        {
            if (!File.Exists(_ffmpeg)) throw new Exception("未找到 ffmpeg：" + _ffmpeg);
            string dir = Path.GetDirectoryName(video);
            string name = Path.GetFileNameWithoutExtension(video) + "_伴奏版.mp4";
            string outPath = Path.Combine(dir, name);
            for (int i = 1; File.Exists(outPath) && i < 1000; i++)
            {
                outPath = Path.Combine(dir, Path.GetFileNameWithoutExtension(video) + "_伴奏版(" + i + ").mp4");
            }
            var psi = new ProcessStartInfo(_ffmpeg,
                "-y -v error -i \"" + video + "\" -i \"" + instrumental + "\" -map 0:v:0 -map 1:a:0 "
                + "-c:v copy -c:a aac -b:a 192k -shortest -movflags +faststart \"" + outPath + "\"");
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardError = true;
            using (var p = Process.Start(psi))
            {
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0 || !File.Exists(outPath))
                    throw new Exception(err);
            }
            return outPath;
        }

        // ---------------- 结果操作 ----------------

        private void BtnPlayInst_Click(object sender, RoutedEventArgs e) { PlayFile(_outInst); }
        private void BtnPlayVoc_Click(object sender, RoutedEventArgs e) { PlayFile(_outVoc); }

        private void PlayFile(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "提示"); }
        }

        private void BtnLoad_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_outVideo) && File.Exists(_outVideo) && _loadVideoCallback != null)
            {
                _loadVideoCallback(_outVideo);
                Close();
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) { Close(); }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_running)
            {
                if (MessageBox.Show(this, "分离还在进行，关闭会中断任务。确定关闭？", "确认",
                                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                {
                    e.Cancel = true;
                    return;
                }
                if (_job != null) _job.Cancel();
            }
            base.OnClosing(e);
        }
    }
}