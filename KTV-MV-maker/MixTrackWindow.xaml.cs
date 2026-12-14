using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace KTV_MV_maker
{
    /// <summary>
    /// 视频混音轨：选一个视频 + 一个音频，画面直接复制（不重编码），
    /// 音频按选择的顺序排成 音轨1 / 音轨2，输出 mp4。
    /// </summary>
    public partial class MixTrackWindow : Window
    {
        private readonly string _ffmpeg;
        private readonly string _ffprobe;
        private bool _busy;
        private Thread _worker;

        public MixTrackWindow(string ffmpegPath, string ffprobePath)
        {
            InitializeComponent();
            ThemePalette.Fill(Resources, ThemePalette.LoadPref());
            Background = (Brush)Resources["Bg"];
            Foreground = (Brush)Resources["Text"];

            _ffmpeg = string.IsNullOrEmpty(ffmpegPath) ? AppPaths.Combine("ffmpeg.exe") : ffmpegPath;
            _ffprobe = string.IsNullOrEmpty(ffprobePath) ? AppPaths.Combine("ffprobe.exe") : ffprobePath;
        }

        // ---------------- 选择文件 ----------------

        private void BtnPickVideo_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "选择视频";
            dlg.Filter = "视频文件|*.mp4;*.mkv;*.mov;*.avi;*.flv;*.ts;*.m2ts;*.wmv;*.webm|所有文件|*.*";
            if (dlg.ShowDialog(this) != true) return;
            txtVideo.Text = dlg.FileName;
            // 输出默认跟着视频走；用户自己改过名字（不以 _双音轨.mp4 结尾）就保留
            string auto = SuggestOutFor(dlg.FileName);
            if (auto != null && (string.IsNullOrWhiteSpace(txtOut.Text) ||
                txtOut.Text.EndsWith("_双音轨.mp4", StringComparison.OrdinalIgnoreCase)))
                txtOut.Text = auto;
            Log("视频：" + Path.GetFileName(dlg.FileName));
        }

        /// <summary>主界面已有视频时预填（不改输出名之外的东西）</summary>
        public void SetVideo(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            txtVideo.Text = path;
            string auto = SuggestOutFor(path);
            if (auto != null && string.IsNullOrWhiteSpace(txtOut.Text)) txtOut.Text = auto;
        }

        private void BtnPickAudio_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Title = "选择音频";
            dlg.Filter = "音频文件|*.mp3;*.wav;*.m4a;*.aac;*.flac;*.ogg;*.opus;*.wma|所有文件|*.*";
            if (dlg.ShowDialog(this) != true) return;
            txtAudio.Text = dlg.FileName;
            Log("音频：" + Path.GetFileName(dlg.FileName));
        }

        private void BtnPickOut_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog dlg = new SaveFileDialog();
            dlg.Title = "输出文件";
            dlg.Filter = "MP4 视频|*.mp4";
            dlg.FileName = string.IsNullOrWhiteSpace(txtOut.Text)
                ? "双音轨.mp4" : Path.GetFileName(txtOut.Text);
            string dir = Path.GetDirectoryName(txtOut.Text);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
            if (dlg.ShowDialog(this) != true) return;
            txtOut.Text = dlg.FileName;
        }

        private void BtnClearVideo_Click(object sender, RoutedEventArgs e) { txtVideo.Text = ""; }
        private void BtnClearAudio_Click(object sender, RoutedEventArgs e) { txtAudio.Text = ""; }

        /// <summary>默认输出：视频同目录、同名 + _双音轨.mp4</summary>
        private static string SuggestOutFor(string videoPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath)) return null;
            try
            {
                string dir = Path.GetDirectoryName(videoPath);
                string name = Path.GetFileNameWithoutExtension(videoPath);
                if (string.IsNullOrEmpty(dir)) return name + "_双音轨.mp4";
                return Path.Combine(dir, name + "_双音轨.mp4");
            }
            catch { return null; }
        }

        // ---------------- 合成 ----------------

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;

            string video = txtVideo.Text.Trim();
            string audio = txtAudio.Text.Trim();
            string outPath = txtOut.Text.Trim();

            if (!File.Exists(video))
            {
                MessageBox.Show(this, "请先选择存在的视频文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!File.Exists(audio))
            {
                MessageBox.Show(this, "请先选择存在的音频文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (string.IsNullOrWhiteSpace(outPath)) outPath = SuggestOutFor(video);
            if (string.IsNullOrWhiteSpace(outPath))
            {
                MessageBox.Show(this, "请先指定输出文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!outPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) outPath += ".mp4";
            if (string.Equals(Path.GetFullPath(outPath), Path.GetFullPath(video), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "输出文件不能和源视频是同一个文件，请换个名字。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (File.Exists(outPath) &&
                MessageBox.Show(this, "输出文件已存在，覆盖？\n" + outPath, "确认", MessageBoxButton.OKCancel,
                    MessageBoxImage.Question) != MessageBoxResult.OK)
                return;

            txtOut.Text = outPath;
            bool audioFirst = cmbOrder.SelectedIndex == 1;
            StartWork(video, audio, outPath, audioFirst);
        }

        private void StartWork(string video, string audio, string outPath, bool audioFirst)
        {
            _busy = true;
            btnStart.IsEnabled = false;
            btnClose.IsEnabled = false;
            btnOpenDir.IsEnabled = false;
            bar.IsIndeterminate = true;
            txtLog.Text = "";

            _worker = new Thread(delegate()
            {
                string err = "";
                bool ok = false;
                try { ok = RunMux(video, audio, outPath, audioFirst, out err); }
                catch (Exception ex) { err = ex.Message; }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _busy = false;
                    bar.IsIndeterminate = false;
                    bar.Value = ok ? 100 : 0;
                    btnStart.IsEnabled = true;
                    btnClose.IsEnabled = true;
                    btnOpenDir.IsEnabled = ok;
                    if (ok) Log("完成：" + outPath);
                    else
                    {
                        Log("失败：" + err);
                        MessageBox.Show(this, "合成失败：\n" + err, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }));
            });
            _worker.IsBackground = true;
            _worker.Start();
        }

        /// <summary>真正的 ffmpeg 封装：画面 copy，音频按顺序排两条轨（非 AAC 自动转 AAC 192k）</summary>
        private bool RunMux(string video, string audio, string outPath, bool audioFirst, out string error)
        {
            error = "";
            bool videoHasAudio = HasAudioStream(video);
            string videoAudioCodec = videoHasAudio ? AudioCodecOf(video) : "";
            string addedCodec = AudioCodecOf(audio);
            bool addedIsAac = string.Equals(addedCodec, "aac", StringComparison.OrdinalIgnoreCase);
            double videoDur = DurationOf(video);

            string outDir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
            string tmp = outPath + ".part.mp4";

            StringBuilder sb = new StringBuilder();
            sb.Append("-y -v error -i \"").Append(video).Append("\" -i \"").Append(audio).Append("\" ");
            sb.Append("-map 0:v:0 ");

            // 音频轨顺序：先排“第一条”，再排“第二条”
            if (!videoHasAudio)
            {
                // 源视频没有音轨：只能写一条（所选音频）
                sb.Append("-map 1:a:0 ");
            }
            else if (audioFirst)
            {
                sb.Append("-map 1:a:0 -map 0:a:0 ");
            }
            else
            {
                sb.Append("-map 0:a:0 -map 1:a:0 ");
            }

            sb.Append("-c:v copy ");

            if (!videoHasAudio)
            {
                sb.Append(addedIsAac ? "-c:a:0 copy " : "-c:a:0 aac -b:a:0 192k ");
            }
            else
            {
                int addedIdx = audioFirst ? 0 : 1;      // 所选音频在输出里的音轨序号
                int videoIdx = audioFirst ? 1 : 0;      // 视频原声在输出里的音轨序号
                sb.Append(IsCopyable(videoAudioCodec) ? "-c:a:" + videoIdx + " copy " : "-c:a:" + videoIdx + " aac -b:a:" + videoIdx + " 192k ");
                sb.Append(addedIsAac ? "-c:a:" + addedIdx + " copy " : "-c:a:" + addedIdx + " aac -b:a:" + addedIdx + " 192k ");

                string nameFirst = audioFirst ? "附加音频" : "原声";
                string nameSecond = audioFirst ? "原声" : "附加音频";
                sb.Append("-metadata:s:a:0 title=\"" + nameFirst + "\" -metadata:s:a:0 handler_name=\"" + nameFirst + "\" -metadata:s:a:0 language=chi ");
                sb.Append("-metadata:s:a:1 title=\"" + nameSecond + "\" -metadata:s:a:1 handler_name=\"" + nameSecond + "\" -metadata:s:a:1 language=chi ");
                sb.Append("-disposition:a:0 default -disposition:a:1 0 ");
            }

            if (videoDur > 0.05)
                sb.Append("-t ").Append(videoDur.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)).Append(" ");
            sb.Append("-movflags +faststart \"").Append(tmp).Append("\"");

            Log("开始合成（画面不重编码）…");
            string ferr;
            bool ok = RunFfmpeg(_ffmpeg, sb.ToString(), out ferr);
            if (!ok || !File.Exists(tmp))
            {
                error = ShortErr(ferr);
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
            try
            {
                if (File.Exists(outPath)) File.Delete(outPath);
                File.Move(tmp, outPath);
            }
            catch (Exception ex)
            {
                error = "写入输出文件失败：" + ex.Message;
                return false;
            }
            Log("音轨：" + (videoHasAudio
                ? (audioFirst ? "1 附加音频 / 2 原声" : "1 原声 / 2 附加音频")
                : "源视频没有音轨，只写入 1 条音频"));
            return true;
        }

        /// <summary>这些音频编码可以原样放 mp4（不用重编码）</summary>
        private static bool IsCopyable(string codec)
        {
            if (string.IsNullOrEmpty(codec)) return false;
            codec = codec.ToLowerInvariant();
            return codec == "aac" || codec == "mp3" || codec == "ac3" || codec == "eac3" || codec == "alac" || codec == "opus";
        }

        // ---------------- ffprobe / ffmpeg 小工具 ----------------

        private bool HasAudioStream(string path)
        {
            string outp = Probe("-v error -select_streams a:0 -show_entries stream=index -of csv=p=0 \"" + path + "\"");
            return outp.Trim().Length > 0;
        }

        private string AudioCodecOf(string path)
        {
            return Probe("-v error -select_streams a:0 -show_entries stream=codec_name -of csv=p=0 \"" + path + "\"").Trim();
        }

        private double DurationOf(string path)
        {
            string s = Probe("-v error -show_entries format=duration -of csv=p=0 \"" + path + "\"").Trim();
            double d;
            if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d))
                return d;
            return 0;
        }

        private string Probe(string args)
        {
            try
            {
                if (!File.Exists(_ffprobe)) return "";
                Process p = new Process();
                p.StartInfo.FileName = _ffprobe;
                p.StartInfo.Arguments = args;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                string outp = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return outp;
            }
            catch { return ""; }
        }

        private static bool RunFfmpeg(string ffmpegPath, string args, out string error)
        {
            error = "";
            try
            {
                Process p = new Process();
                p.StartInfo.FileName = ffmpegPath;
                p.StartInfo.Arguments = args;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                p.StandardOutput.ReadToEnd();
                error = p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0 && string.IsNullOrEmpty(error)) error = "ffmpeg 退出码 " + p.ExitCode;
                return p.ExitCode == 0;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string ShortErr(string s)
        {
            if (string.IsNullOrEmpty(s)) return "未知原因";
            s = s.Trim();
            if (s.Length > 500) s = s.Substring(s.Length - 500);
            return s;
        }

        // ---------------- 界面小动作 ----------------

        private void Log(string text)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { Log(text); }));
                return;
            }
            txtLog.Text = string.IsNullOrEmpty(txtLog.Text) ? text : txtLog.Text + "\n" + text;
        }

        private void BtnOpenDir_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = Path.GetDirectoryName(txtOut.Text.Trim());
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) dir = Path.GetDirectoryName(txtVideo.Text.Trim());
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch { }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                if (MessageBox.Show(this, "正在合成，现在关闭会中断任务，确定关闭？", "确认",
                        MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            }
            Close();
        }
    }
}