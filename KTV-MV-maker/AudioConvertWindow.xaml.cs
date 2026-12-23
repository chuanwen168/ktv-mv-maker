using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace KTV_MV_maker
{
    /// <summary>队列里的一条转码任务（绑定到列表，必须是属性不能是字段）</summary>
    public class AudioJob
    {
        public string Path;
        private string _status = "等待中";
        private string _outPath = "";

        public AudioJob(string path) { Path = path; }

        public string Name { get { return System.IO.Path.GetFileName(Path); } }

        public string Status
        {
            get { return _status; }
            set { _status = value; }
        }

        public string OutPath
        {
            get { return _outPath; }
            set { _outPath = value; }
        }
    }

    public partial class AudioConvertWindow : Window
    {
        private readonly List<AudioJob> _jobs = new List<AudioJob>();
        private readonly string _ffmpeg;
        private volatile bool _running;
        private volatile bool _stopRequested;
        private Process _current;
        // 开始转换时在 UI 线程取好的快照（后台线程不能碰控件）
        private string _runOutDir = "";
        private int _runBitrate = 128;

        public AudioConvertWindow(string ffmpegPath)
        {
            InitializeComponent();
            _ffmpeg = ffmpegPath;

            // 跟随主窗口的深/浅主题（色板统一在 ThemePalette）
            ThemePalette.Fill(Resources, ThemePalette.LoadPref());
            Background = (Brush)Resources["Bg"];
            Foreground = (Brush)Resources["Text"];

            lstJobs.ItemsSource = _jobs;
            RefreshQueueState();
        }

        // ---------------- 队列维护 ----------------

        // 支持常见音频格式，也支持视频容器：视频默认取第一条音频轨道（-map 0:a:0）转 AAC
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

        /// <summary>是不是可转码的文件（音频或带音轨的视频容器）</summary>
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
                if (string.Equals(_jobs[i].Path, path, StringComparison.OrdinalIgnoreCase)) return;   // 去重
            _jobs.Add(new AudioJob(path));
        }

        private void AddPaths(string[] paths)
        {
            int before = _jobs.Count;
            for (int i = 0; i < paths.Length; i++) AddPath(paths[i]);
            lstJobs.Items.Refresh();
            RefreshQueueState();
            if (_jobs.Count > before) txtStatus.Text = "已加入 " + (_jobs.Count - before) + " 个文件";
        }

        private void RefreshQueueState()
        {
            bool empty = _jobs.Count == 0;
            txtQueueEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            txtQueueInfo.Text = empty ? "队列为空，拖入或点「添加文件…」" : ("队列 " + _jobs.Count + " 个文件");
            btnRemove.IsEnabled = !empty;
            btnClear.IsEnabled = !empty;
            btnStart.IsEnabled = !empty && !_running;
        }

        private void BtnAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog();
            dlg.Title = "选择要转成 AAC 的音频 / 视频（可多选）";
            dlg.Filter = "音频 / 视频 (*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.wma;*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.flv;*.ts;*.webm;*.rmvb)"
                       + "|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.wma;*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.flv;*.ts;*.webm;*.rmvb"
                       + "|音频文件 (*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.wma)|*.mp3;*.wav;*.flac;*.m4a;*.aac;*.ogg;*.wma"
                       + "|视频文件 (*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.flv;*.ts;*.webm)|*.mp4;*.mkv;*.mov;*.avi;*.wmv;*.flv;*.ts;*.webm"
                       + "|所有文件 (*.*)|*.*";
            dlg.Multiselect = true;
            if (dlg.ShowDialog(this) == true) AddPaths(dlg.FileNames);
        }

        private void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            if (_running) { MessageBox.Show(this, "转换进行中，先点「停止」再改队列。", "提示"); return; }
            for (int i = lstJobs.SelectedItems.Count - 1; i >= 0; i--)
                _jobs.Remove((AudioJob)lstJobs.SelectedItems[i]);
            lstJobs.Items.Refresh();
            RefreshQueueState();
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            if (_running) { MessageBox.Show(this, "转换进行中，先点「停止」再清空。", "提示"); return; }
            _jobs.Clear();
            progress.Value = 0;
            txtStatus.Text = "队列已清空";
            txtSummary.Text = "";
            lstJobs.Items.Refresh();
            RefreshQueueState();
        }

        // 拖入
        private void Jobs_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Jobs_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
            int before = _jobs.Count;
            for (int i = 0; i < files.Length; i++)
            {
                if (Directory.Exists(files[i]))
                {
                    // 拖进来的文件夹：取里面第一层的音频/视频文件
                    foreach (string f in Directory.GetFiles(files[i]))
                        if (IsSupported(f)) AddPath(f);
                }
                else AddPath(files[i]);
            }
            lstJobs.Items.Refresh();
            RefreshQueueState();
            int added = _jobs.Count - before;
            txtStatus.Text = added > 0 ? ("已加入 " + added + " 个文件") : "没有可用的文件（支持 mp3/flac/wav/m4a/aac/ogg/wma，以及 mp4/mkv/mov/avi/wmv/flv/ts/webm 等视频）";
        }

        // ---------------- 参数 / 路径 ----------------

        private int SelectedBitrate()
        {
            var item = cmbBitrate.SelectedItem as ComboBoxItem;
            if (item == null || item.Tag == null) return 128;
            int br;
            if (!int.TryParse(item.Tag.ToString(), out br)) return 128;
            if (br < 64) br = 64;
            if (br > 256) br = 256;
            return br;
        }

        private string OutDir()
        {
            string d = (txtOutDir.Text == null ? "" : txtOutDir.Text.Trim());
            return d;
        }

        private string UniqueOut(string dir, string baseName)
        {
            string p = System.IO.Path.Combine(dir, baseName + ".m4a");
            if (!File.Exists(p)) return p;
            for (int i = 1; i < 1000; i++)
            {
                p = System.IO.Path.Combine(dir, baseName + "(" + i + ").m4a");
                if (!File.Exists(p)) return p;
            }
            return System.IO.Path.Combine(dir, baseName + "_" + DateTime.Now.Ticks + ".m4a");
        }

        private void BtnBrowseOut_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog();
            dlg.Description = "选择 AAC 输出目录（留空则与源文件同目录）";
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) txtOutDir.Text = dlg.SelectedPath;
        }

        private void BtnOpenDir_Click(object sender, RoutedEventArgs e)
        {
            string dir = OutDir();
            if (dir.Length == 0)
            {
                for (int i = 0; i < _jobs.Count; i++)
                {
                    string d = System.IO.Path.GetDirectoryName(_jobs[i].Path);
                    if (!string.IsNullOrEmpty(d)) { dir = d; break; }
                }
            }
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) { MessageBox.Show(this, "还没有可打开的目录。", "提示"); return; }
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) { Close(); }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_running)
            {
                if (MessageBox.Show(this, "转换还在进行，关闭会中断当前文件。确定关闭？", "确认",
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

        // ---------------- 执行 ----------------

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_running) return;
            if (!File.Exists(_ffmpeg))
            {
                MessageBox.Show(this, "未找到 ffmpeg：" + _ffmpeg, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (_jobs.Count == 0) return;

            string dir = OutDir();
            if (dir.Length > 0 && !Directory.Exists(dir))
            {
                MessageBox.Show(this, "输出目录不存在：" + dir, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 只跑还没成功的（失败的允许重跑）
            int pending = 0;
            for (int i = 0; i < _jobs.Count; i++)
                if (_jobs[i].Status != "完成") pending++;
            if (pending == 0)
            {
                MessageBox.Show(this, "队列里的文件都转完了。要重转请先「清空」后重新添加。", "提示");
                return;
            }

            _stopRequested = false;
            _running = true;
            btnStart.IsEnabled = false;
            btnStop.IsEnabled = true;
            btnAdd.IsEnabled = false;
            progress.Value = 0;
            txtSummary.Text = "";
            txtStatus.Text = "准备开始…";

            int br = SelectedBitrate();
            _runBitrate = br;
            _runOutDir = OutDir();
            var thread = new Thread(delegate() { RunQueue(br); });
            thread.IsBackground = true;
            thread.Start();
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            _stopRequested = true;
            btnStop.IsEnabled = false;
            txtStatus.Text = "正在停止（等当前文件退出）…";
            KillCurrent();
        }

        private void RunQueue(int bitrate)
        {
            int total = 0;
            for (int i = 0; i < _jobs.Count; i++) if (_jobs[i].Status != "完成") total++;

            int index = 0;
            int ok = 0, fail = 0, stopped = 0;

            for (int i = 0; i < _jobs.Count; i++)
            {
                AudioJob job = _jobs[i];
                if (job.Status == "完成") continue;

                if (_stopRequested)
                {
                    SetStatus(job, "已停止");
                    stopped++;
                    continue;
                }

                index++;
                SetStatus(job, "转换中…");
                SetStatusText("(" + index + "/" + total + ") 正在转换：" + job.Name);
                SetProgress((index - 1) * 100 / total);

                string dir = _runOutDir;
                if (dir.Length == 0) dir = System.IO.Path.GetDirectoryName(job.Path);
                string outPath = UniqueOut(dir, System.IO.Path.GetFileNameWithoutExtension(job.Path));
                job.OutPath = outPath;
                RefreshList();

                string err;
                bool success = ConvertOne(job.Path, outPath, bitrate, index, total, out err);

                if (_stopRequested)
                {
                    SetStatus(job, "已停止");
                    if (File.Exists(outPath)) { try { File.Delete(outPath); } catch { } }
                    job.OutPath = "";
                    stopped++;
                }
                else if (success && File.Exists(outPath))
                {
                    SetStatus(job, "完成");
                    ok++;
                }
                else
                {
                    SetStatus(job, "失败");
                    if (File.Exists(outPath)) { try { File.Delete(outPath); } catch { } }
                    job.OutPath = "";
                    fail++;
                    if (!string.IsNullOrEmpty(err)) SetStatusText("失败：" + job.Name + " — " + Shorten(err, 160));
                }
                RefreshList();
                SetProgress(index * 100 / total);
            }

            Finish(ok, fail, stopped);
        }

        /// <summary>调 ffmpeg 把单个文件转成 AAC（.m4a）；视频只取第 1 条音频轨（-map 0:a:0 -vn）</summary>
        private bool ConvertOne(string src, string dst, int bitrate, int fileIndex, int fileTotal, out string err)
        {
            err = "";
            try
            {
                // 视频里可能根本没有音轨：先探测一下，给一句看得懂的失败原因
                if (!HasAudioTrack(src))
                {
                    err = "没有音频轨道（该" + (IsVideoFile(src) ? "视频" : "文件") + "不含音频流）";
                    return false;
                }

                double durMs = ProbeDurationMs(src);

                var psi = new ProcessStartInfo();
                psi.FileName = _ffmpeg;
                psi.Arguments = "-y -hide_banner -nostats -loglevel error -progress pipe:1 -i \"" + src + "\" -map 0:a:0 -vn -c:a aac -b:a " + bitrate + "k -movflags +faststart \"" + dst + "\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardOutput = true;

                var p = new Process();
                p.StartInfo = psi;

                // stderr 只收错误文本，异步读，避免和 stdout 抢管道卡死
                var errSb = new System.Text.StringBuilder();
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null && errSb.Length < 4000) errSb.AppendLine(e.Data);
                };

                p.Start();
                _current = p;
                p.BeginErrorReadLine();

                // stdout 是 -progress 的输出：out_time_ms=微秒
                double lastFrac = -1;
                try
                {
                    string line;
                    while ((line = p.StandardOutput.ReadLine()) != null)
                    {
                        if (_stopRequested) break;
                        if (!line.StartsWith("out_time_ms=")) continue;
                        double us;
                        if (!double.TryParse(line.Substring(12), out us)) continue;
                        double frac = durMs > 0 ? (us / 1000.0) / durMs : 0;
                        if (frac < 0) frac = 0;
                        if (frac > 1) frac = 1;
                        if (frac - lastFrac < 0.005) continue;      // 太密的更新丢掉，别把 UI 刷爆
                        lastFrac = frac;
                        int pct = (int)(((fileIndex - 1) + frac) * 100.0 / fileTotal);
                        SetProgress(pct);
                        SetStatusText("(" + fileIndex + "/" + fileTotal + ") 正在转换：" +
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

        /// <summary>ffprobe 检查文件里有没有音频流；探测不到信息时按"有"处理，交给 ffmpeg 报错</summary>
        private bool HasAudioTrack(string src)
        {
            try
            {
                string probe = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_ffmpeg), "ffprobe.exe");
                if (!File.Exists(probe)) return true;
                var psi = new ProcessStartInfo();
                psi.FileName = probe;
                psi.Arguments = "-v error -select_streams a:0 -show_entries stream=index -of csv=p=0 \"" + src + "\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var p = new Process();
                p.StartInfo = psi;
                p.Start();
                string s = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                return s.Length > 0;
            }
            catch { return true; }
        }

        /// <summary>ffprobe 取音频时长（毫秒），拿不到返回 0</summary>
        private double ProbeDurationMs(string src)
        {
            try
            {
                string probe = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_ffmpeg), "ffprobe.exe");
                if (!File.Exists(probe)) return 0;
                var psi = new ProcessStartInfo();
                psi.FileName = probe;
                psi.Arguments = "-v error -show_entries format=duration -of csv=p=0 \"" + src + "\"";
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var p = new Process();
                p.StartInfo = psi;
                p.Start();
                string s = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                double sec;
                if (double.TryParse(s, System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo.InvariantCulture, out sec))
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

        private void SetStatus(AudioJob job, string status) { job.Status = status; }

        private void RefreshList()
        {
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                lstJobs.Items.Refresh();
            }));
        }

        private void SetStatusText(string text)
        {
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                txtStatus.Text = text;
            }));
        }

        private void SetProgress(int percent)
        {
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                progress.Value = percent;
            }));
        }

        private void Finish(int ok, int fail, int stopped)
        {
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                _running = false;
                btnStart.IsEnabled = _jobs.Count > 0;
                btnStop.IsEnabled = false;
                btnAdd.IsEnabled = true;
                btnRemove.IsEnabled = _jobs.Count > 0;
                btnClear.IsEnabled = _jobs.Count > 0;
                if (!_stopRequested) progress.Value = 100;
                txtStatus.Text = _stopRequested
                    ? ("已停止（完成 " + ok + "，失败 " + fail + "，未处理 " + stopped + "）")
                    : ("转换结束：完成 " + ok + "，失败 " + fail);
                txtSummary.Text = "输出格式 .m4a（AAC）· " + _runBitrate + " kbps";
                btnStart.Content = "开始转换";
            }));
        }
    }
}
