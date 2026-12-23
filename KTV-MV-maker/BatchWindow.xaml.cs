using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using WinForms = System.Windows.Forms;

namespace KTV_MV_maker
{
    /// <summary>一条批量任务</summary>
    public class BatchItem
    {
        public string VideoPath { get; set; }
        public string LyricPath { get; set; }
        public string Status { get; set; }
        public bool Matched { get { return !string.IsNullOrEmpty(LyricPath); } }

        public override string ToString()
        {
            string v = Path.GetFileName(VideoPath);
            string l = Matched ? Path.GetFileName(LyricPath) : "（未匹配到歌词）";
            return string.Format("{0,-34} ← {1,-30} [{2}]", Short(v, 34), Short(l, 30), Status);
        }

        private static string Short(string s, int max)
        {
            if (s == null) return "";
            if (s.Length <= max) return s;
            return s.Substring(0, max - 1) + "…";
        }
    }

    /// <summary>
    /// 批量合成：选视频文件夹 + 歌词文件夹 → 按「歌手-歌名」自动配对 → 逐首合成。
    /// 复用主窗口当前的字幕/画质/分辨率/水印/编码设置；每首歌的歌词偏移强制归零。
    /// </summary>
    public partial class BatchWindow : Window
    {
        private ExportOptions _template;
        private string _ffmpegPath;
        private List<BatchItem> _items = new List<BatchItem>();
        private Thread _worker;
        private volatile bool _stopRequested;
        private volatile bool _running;

        public BatchWindow(ExportOptions template, string ffmpegPath)
        {
            InitializeComponent();
            _template = template;
            _ffmpegPath = ffmpegPath;
            txtState.Text = "就绪：先选两个文件夹，再点「扫描并配对」";
        }

        // ---------------- 文件夹选择 ----------------

        private void BtnVideoDir_Click(object sender, RoutedEventArgs e)
        {
            string d = PickFolder("选择视频文件夹");
            if (d != null) txtVideoDir.Text = d;
        }

        private void BtnLyricDir_Click(object sender, RoutedEventArgs e)
        {
            string d = PickFolder("选择歌词文件夹");
            if (d != null) txtLyricDir.Text = d;
        }

        private void BtnOutDir_Click(object sender, RoutedEventArgs e)
        {
            string d = PickFolder("选择输出文件夹");
            if (d != null) txtOutDir.Text = d;
        }

        private string PickFolder(string title)
        {
            using (WinForms.FolderBrowserDialog dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = title;
                dlg.ShowNewFolderButton = true;
                if (dlg.ShowDialog() == WinForms.DialogResult.OK) return dlg.SelectedPath;
            }
            return null;
        }

        private void BtnOpen_Click(object sender, RoutedEventArgs e)
        {
            string d = txtOutDir.Text.Trim();
            if (d.Length == 0 || !Directory.Exists(d))
            {
                MessageBox.Show(this, "请先选择输出文件夹。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", "\"" + d + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开文件夹失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ---------------- 扫描配对 ----------------

        private static readonly string[] VideoExts = { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".m4v", ".ts", ".mpg", ".mpeg", ".webm" };
        private static readonly string[] LyricExts = { ".krc", ".ksc", ".lyc", ".lrc" };

        private void BtnScan_Click(object sender, RoutedEventArgs e)
        {
            string vd = txtVideoDir.Text.Trim();
            string ld = txtLyricDir.Text.Trim();
            if (vd.Length == 0 || !Directory.Exists(vd))
            {
                MessageBox.Show(this, "视频文件夹不存在，请先选择。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (ld.Length == 0 || !Directory.Exists(ld))
            {
                MessageBox.Show(this, "歌词文件夹不存在，请先选择。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            List<string> videos = ListFiles(vd, VideoExts);
            List<string> lyrics = ListFiles(ld, LyricExts);
            List<BatchItem> items = new List<BatchItem>();
            foreach (string v in videos)
            {
                string vk = KeyOf(v);
                BatchItem it = new BatchItem();
                it.VideoPath = v;
                it.Status = "待合成";

                string best = null;
                int bestScore = -1;
                foreach (string l in lyrics)
                {
                    int sc = Score(vk, KeyOf(l));
                    if (sc > bestScore) { bestScore = sc; best = l; }
                }
                if (bestScore >= 0) it.LyricPath = best;
                else it.Status = "无对应歌词";

                items.Add(it);
            }

            _items = items;
            lstTasks.Items.Clear();
            foreach (BatchItem it in _items) lstTasks.Items.Add(it);

            int matched = 0;
            foreach (BatchItem it in _items) if (it.Matched) matched++;
            txtSummary.Text = string.Format("视频 {0} 首 / 歌词 {1} 个 / 配对成功 {2} 首", videos.Count, lyrics.Count, matched);
            txtState.Text = matched == 0 ? "没有配对成功的歌曲：请检查两边文件名（如 BY2 - 我知道.mkv ↔ BY2 - 我知道.krc）" : "配对完成，可点「开始批量合成」";
        }

        private static List<string> ListFiles(string dir, string[] exts)
        {
            List<string> list = new List<string>();
            try
            {
                foreach (string f in Directory.GetFiles(dir))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    foreach (string x in exts)
                    {
                        if (ext == x) { list.Add(f); break; }
                    }
                }
            }
            catch { }
            list.Sort();
            return list;
        }

        /// <summary>文件名归一化：只保留字母/数字/汉字，全部小写，用于跨扩展名配对</summary>
        private static string KeyOf(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            StringBuilder sb = new StringBuilder();
            foreach (char c in name)
            {
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>配对打分：完全一致 &gt; 前缀一致 &gt; 包含；-1=不匹配</summary>
        private static int Score(string vk, string lk)
        {
            if (vk.Length == 0 || lk.Length == 0) return -1;
            if (vk == lk) return 100;
            int diff = Math.Abs(vk.Length - lk.Length);
            if (vk.StartsWith(lk, StringComparison.Ordinal) || lk.StartsWith(vk, StringComparison.Ordinal))
                return Math.Max(1, 90 - diff);
            if (vk.Contains(lk) || lk.Contains(vk))
                return Math.Max(1, 70 - diff);
            return -1;
        }

        // ---------------- 开始 / 停止 ----------------

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_running) return;
            if (_items == null || _items.Count == 0)
            {
                MessageBox.Show(this, "请先点「扫描并配对」。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string outDir = txtOutDir.Text.Trim();
            if (outDir.Length == 0)
            {
                MessageBox.Show(this, "请选择输出文件夹。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!File.Exists(_ffmpegPath))
            {
                MessageBox.Show(this, "未找到 ffmpeg：" + _ffmpegPath, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            try { Directory.CreateDirectory(outDir); }
            catch (Exception ex)
            {
                MessageBox.Show(this, "输出文件夹不可用：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            int matched = 0;
            foreach (BatchItem it in _items) if (it.Matched) matched++;
            if (matched == 0)
            {
                MessageBox.Show(this, "没有配对成功的歌曲。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _stopRequested = false;
            _running = true;
            btnStart.IsEnabled = false;
            btnScan.IsEnabled = false;
            btnStop.IsEnabled = true;
            txtState.Text = "开始批量合成...";

            _worker = new Thread(delegate() { RunBatch(outDir); });
            _worker.IsBackground = true;
            _worker.Name = "BatchExport";
            _worker.Start();
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            _stopRequested = true;
            txtState.Text = "已请求停止：当前这首合成完就停（正在写文件不能硬中断，避免坏文件）";
        }

        private void RunBatch(string outDir)
        {
            int total = 0;
            foreach (BatchItem it in _items) if (it.Matched) total++;
            int index = 0;
            int okCount = 0, failCount = 0;

            foreach (BatchItem it in _items)
            {
                if (!it.Matched) continue;
                if (_stopRequested) break;
                index++;
                SetItemStatus(it, "解析歌词…");

                try
                {
                    string plain = KrcDecoderLoader.LoadPlainText(it.LyricPath);
                    KrcLyrics lyrics = KrcParser.Parse(plain);
                    string note = "";
                    bool wordTimed = KrcParser.PlainHasWordTimestamps(plain) || KrcParser.HasWordTimestamps(lyrics);
                    if (!wordTimed) note = "（非逐字歌词，按整句近似）";
                    lyrics.FillMissingInfoFromFileName(it.VideoPath);

                    string outPath = Path.Combine(outDir,
                        Path.GetFileNameWithoutExtension(it.VideoPath) + "_双排歌词" + BatchExt());

                    ExportOptions opt = CloneOptions(_template);
                    opt.TimeOffsetMs = 0;      // 批量：每首歌都从 0 偏移开始

                    MvExporter ex = new MvExporter();
                    ex.FfmpegPath = _ffmpegPath;
                    ManualResetEvent done = new ManualResetEvent(false);
                    bool itemOk = false;
                    string itemMsg = "";
                    int capturedIndex = index;
                    int capturedTotal = total;
                    string capturedName = Path.GetFileNameWithoutExtension(it.VideoPath);

                    ex.ProgressChanged = delegate(int percent, string message)
                    {
                        int overall = capturedTotal > 0 ? (int)(((capturedIndex - 1) * 100.0 + percent) / capturedTotal) : percent;
                        Dispatcher.BeginInvoke(new Action(delegate()
                        {
                            progress.Value = Math.Max(0, Math.Min(100, overall));
                            txtState.Text = string.Format("第 {0}/{1} 首：{2}　{3}", capturedIndex, capturedTotal, capturedName, message);
                        }));
                    };
                    ex.Completed = delegate(bool ok2, string message2)
                    {
                        itemOk = ok2;
                        itemMsg = message2;
                        done.Set();
                    };

                    SetItemStatus(it, "合成中" + note);
                    ex.Export(it.VideoPath, lyrics, outPath, opt);
                    done.WaitOne();

                    if (itemOk)
                    {
                        okCount++;
                        SetItemStatus(it, "完成" + note);
                    }
                    else
                    {
                        failCount++;
                        string first = itemMsg == null ? "未知错误" : itemMsg.Replace("\r", " ").Replace("\n", " ");
                        if (first.Length > 80) first = first.Substring(0, 80) + "…";
                        SetItemStatus(it, "失败：" + first);
                    }
                }
                catch (Exception ex2)
                {
                    failCount++;
                    SetItemStatus(it, "失败：" + ex2.Message);
                }
            }

            bool stopped = _stopRequested;
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                _running = false;
                btnStart.IsEnabled = true;
                btnScan.IsEnabled = true;
                btnStop.IsEnabled = false;
                progress.Value = 100;
                txtState.Text = string.Format("{0}：成功 {1} 首，失败 {2} 首{3}",
                    stopped ? "已停止" : "批量结束", okCount, failCount,
                    stopped ? "（剩余任务未处理）" : "");
            }));
        }

        private string BatchExt()
        {
            if (_template != null && _template.SoftSubtitleMkv) return ".mkv";
            string ext = _template == null ? "" : _template.ContainerExt;
            if (string.IsNullOrEmpty(ext)) ext = ".mp4";
            return ext;
        }

        private static ExportOptions CloneOptions(ExportOptions s)
        {
            ExportOptions o = new ExportOptions();
            o.ShowNextLine = s.ShowNextLine;
            o.Crf = s.Crf;
            o.Preset = s.Preset;
            o.VideoCodec = s.VideoCodec;
            o.FontSize = s.FontSize;
            o.TextColor = s.TextColor;
            o.KaraokeColor = s.KaraokeColor;
            o.TitleColor = s.TitleColor;
            o.ShowInfo = s.ShowInfo;
            o.TimeOffsetMs = 0;
            o.FontName = s.FontName;
            o.FontFilePath = s.FontFilePath;
            o.TitleFontName = s.TitleFontName;
            o.AuthorText = s.AuthorText;
            o.IntroBottomRatio = s.IntroBottomRatio;
            o.TitleFontFilePath = s.TitleFontFilePath;
            o.Effect = s.Effect;
            o.Countdown = s.Countdown;
            o.CountdownChar = s.CountdownChar;
            o.CountdownColor = s.CountdownColor;
            o.SizeMode = s.SizeMode;
            o.SoftSubtitleMkv = s.SoftSubtitleMkv;
            o.UseHardwareAcceleration = s.UseHardwareAcceleration;
            o.ContainerExt = s.ContainerExt;
            o.WatermarkEnabled = s.WatermarkEnabled;
            o.WatermarkPath = s.WatermarkPath;
            o.WatermarkPosition = s.WatermarkPosition;
            o.WatermarkWidthPercent = s.WatermarkWidthPercent;
            o.WatermarkHeightPercent = s.WatermarkHeightPercent;
            o.WatermarkFreePosition = s.WatermarkFreePosition;
            o.WatermarkXPercent = s.WatermarkXPercent;
            o.WatermarkYPercent = s.WatermarkYPercent;
            o.WatermarkOpacity = s.WatermarkOpacity;
            return o;
        }

        private void SetItemStatus(BatchItem it, string status)
        {
            it.Status = status;
            Dispatcher.BeginInvoke(new Action(delegate()
            {
                lstTasks.Items.Refresh();
            }));
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_running)
            {
                MessageBoxResult r = MessageBox.Show(this,
                    "批量合成还在进行中，关闭窗口会等当前这首写完再退出，确定关闭吗？",
                    "批量合成进行中", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (r != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                _stopRequested = true;
                try { if (_worker != null) _worker.Join(5000); }
                catch { }
            }
            base.OnClosing(e);
        }
    }
}
