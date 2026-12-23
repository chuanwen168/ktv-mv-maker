using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace KTV_MV_maker
{
    /// <summary>输出分辨率预设（KTV 大屏只有横屏）</summary>
    public enum OutputSizeMode
    {
        Source = 0,      // 跟随源视频
        Hd1080 = 1,      // 1920×1080 横屏
        Hd720 = 2,       // 1280×720 横屏
        Hd480 = 3        // 854×480 横屏（低配 KTV 机 / 小容量用）
    }

    /// <summary>水印九宫格位置</summary>
    public enum WatermarkPos
    {
        TopLeft = 0, TopCenter = 1, TopRight = 2,
        MiddleLeft = 3, Center = 4, MiddleRight = 5,
        BottomLeft = 6, BottomCenter = 7, BottomRight = 8
    }

    /// <summary>MV 合成参数</summary>
    public class ExportOptions
    {
        /// <summary>是否生成"下一句"小字行（双排歌词）</summary>
        public bool ShowNextLine = true;
        /// <summary>H.264 质量（18-28，越小越清晰）</summary>
        public int Crf = 20;
        /// <summary>编码速度预设</summary>
        public string Preset = "medium";
        /// <summary>视频编码器：libx264 或 libx265</summary>
        public string VideoCodec = "libx264";
        /// <summary>歌词字号基准（按 720p 画面高度，实际随视频高度等比缩放）</summary>
        public int FontSize = 90;
        /// <summary>未唱文字颜色（ASS 格式 &amp;H00BBGGRR，上下排同色）</summary>
        public string TextColor = "&H00FFFFFF";
        /// <summary>已唱部分颜色（卡拉OK填充，ASS 格式 &amp;H00BBGGRR）</summary>
        public string KaraokeColor = "&H0000C8FF";
        /// <summary>开场标题/词曲信息行颜色（ASS 格式 &amp;H00BBGGRR），与正文歌词分开设置</summary>
        public string TitleColor = "&H00FF00FF";
        /// <summary>是否在片头显示歌曲信息行（歌名 / 作词 / 作曲 / 演唱）</summary>
        public bool ShowInfo = true;
        /// <summary>整首歌时间轴偏移（毫秒）：负数=歌词提前、正数=歌词延后；标题/词曲信息行不参与</summary>
        public int TimeOffsetMs = 0;
        /// <summary>字幕字体族名（默认随程序携带的阿里普惠体 3.0）</summary>
        public string FontName = AssBuilder.DefaultFontName;
        /// <summary>字体文件绝对路径（空=用程序目录 fonts\\ 自带字体）</summary>
        public string FontFilePath = "";
        /// <summary>片头歌名单独使用的字体族名（空=跟随正文字体）</summary>
        public string TitleFontName = "";
        /// <summary>片头歌名字体文件绝对路径（fonts 目录字体才有值）</summary>
        public string TitleFontFilePath = "";
        /// <summary>片头歌名字号（720p 基准像素；0=跟随正文字号）</summary>
        public int TitleFontSize = 0;
        /// <summary>片头「作者：」行内容（空=不显示这一行）</summary>
        public string AuthorText = "";
        /// <summary>片头信息块底边在画面高度上的比例（0.2~0.94，越大越靠下）</summary>
        public double IntroBottomRatio = 0.88;
        /// <summary>卡拉OK变色特效</summary>
        public KaraokeEffect Effect = KaraokeEffect.Sweep;
        /// <summary>是否在第一句开唱前显示倒计时提示</summary>
        public bool Countdown = true;
        /// <summary>倒计时图案（单色符号）</summary>
        public string CountdownChar = "★";
        /// <summary>倒计时图案颜色（ASS 格式 &amp;H00BBGGRR）</summary>
        public string CountdownColor = "&H00FFA800";

        /// <summary>输出分辨率预设</summary>
        public OutputSizeMode SizeMode = OutputSizeMode.Source;
        /// <summary>是否导出为"MKV 内嵌字幕（不烧录）"，字幕作为可开关的字幕轨</summary>
        public bool SoftSubtitleMkv = false;
        /// <summary>是否尝试硬件编码（NVENC/QSV），不支持时自动回落 CPU 编码</summary>
        public bool UseHardwareAcceleration = true;
        /// <summary>输出容器扩展名（含点，如 ".mp4" / ".mkv"）</summary>
        public string ContainerExt = ".mp4";

        /// <summary>是否叠加图片水印</summary>
        public bool WatermarkEnabled = false;
        /// <summary>水印图片路径（PNG 透明底最好）</summary>
        public string WatermarkPath = "";
        /// <summary>水印位置（九宫格）</summary>
        public WatermarkPos WatermarkPosition = WatermarkPos.BottomRight;
        /// <summary>水印宽度占画面宽度的百分比（5-80）</summary>
        public int WatermarkWidthPercent = 18;
        /// <summary>水印不透明度（0-100）</summary>
        public int WatermarkOpacity = 60;
        /// <summary>水印高度占画面高度的百分比（0 = 按原图宽高比，随宽度自动算）</summary>
        public int WatermarkHeightPercent = 0;
        /// <summary>自由位置：true 时按 X/Y 百分比摆放，忽略九宫格</summary>
        public bool WatermarkFreePosition = false;
        /// <summary>自由位置横向百分比（0=最左，100=最右；按"可移动范围 W-w"计算）</summary>
        public int WatermarkXPercent = 100;
        /// <summary>自由位置纵向百分比（0=最上，100=最下；按"可移动范围 H-h"计算）</summary>
        public int WatermarkYPercent = 100;
    }

    /// <summary>
    /// MV 合成导出器：把视频 + 双排卡拉OK歌词字幕烧录为带歌词的 MV，
    /// 也支持"MKV 内嵌字幕（不烧录）"、横屏分辨率转换、图片水印、硬件编码自动探测。
    /// </summary>
    public class MvExporter
    {
        /// <summary>ffmpeg 可执行文件路径（程序目录，绿色便携）</summary>
        public string FfmpegPath = AppPaths.Combine("ffmpeg.exe");
        /// <summary>ffprobe 可执行文件路径</summary>
        public string FfprobePath = AppPaths.Combine("ffprobe.exe");
        /// <summary>临时目录（ASS 字幕等中间文件，纯 ASCII 路径避免滤镜转义问题）</summary>
        public string TempDir = AppPaths.Combine("mv_tmp");

        /// <summary>进度回调（百分比，消息）</summary>
        public Action<int, string> ProgressChanged;
        /// <summary>完成回调（是否成功，消息）</summary>
        public Action<bool, string> Completed;

        /// <summary>最近一次导出实际使用的编码器说明（如 "h264_nvenc 硬件编码"）</summary>
        public string LastEncoderNote = "";

        // 编码器可用性缓存：同一台机器只需探测一次
        private static Dictionary<string, bool> _encoderCache = new Dictionary<string, bool>();
        private static readonly object _cacheLock = new object();

        /// <summary>开始导出（异步，内部开后台线程）</summary>
        public void Export(string videoPath, KrcLyrics lyrics, string outputPath, ExportOptions options)
        {
            Thread worker = new Thread(delegate() { RunExport(videoPath, lyrics, outputPath, options); });
            worker.IsBackground = true;
            worker.Name = "MvExporter";
            worker.Start();
        }

        private void RunExport(string videoPath, KrcLyrics lyrics, string outputPath, ExportOptions options)
        {
            try
            {
                if (!File.Exists(FfmpegPath))
                {
                    Fail("未找到 ffmpeg.exe，请确认程序目录（exe 同目录）ffmpeg.exe 存在");
                    return;
                }
                if (!File.Exists(videoPath))
                {
                    Fail("视频文件不存在：" + videoPath);
                    return;
                }

                // 1. 探测视频分辨率与时长
                Report(2, "正在探测视频信息...");
                int width, height;
                double durationMs;
                if (!ProbeVideo(videoPath, out width, out height, out durationMs))
                {
                    Fail("无法探测视频分辨率/时长（ffprobe 执行失败）");
                    return;
                }

                // 2. 计算输出画面尺寸（原样 / 1080p / 720p 横屏）
                int tw, th;
                ComputeTargetSize(width, height, options.SizeMode, out tw, out th);
                bool needScale = (tw != width || th != height);

                // 3. 生成 ASS 字幕（按目标尺寸排版，字号才和画面比例一致）
                Report(5, "正在生成卡拉OK字幕...");
                Directory.CreateDirectory(TempDir);
                string assPath = Path.Combine(TempDir, "subtitle.ass");
                string ass = AssBuilder.Build(lyrics, tw, th, options.ShowNextLine,
                    options.FontSize, options.TextColor, options.KaraokeColor, options.TimeOffsetMs,
                    options.FontName, options.Effect, options.Countdown, options.CountdownChar, options.CountdownColor,
                    options.TitleColor, options.ShowInfo, options.TitleFontName, options.TitleFontSize,
                    options.AuthorText, options.IntroBottomRatio);
                File.WriteAllText(assPath, ass, new UTF8Encoding(false));

                // 字体随程序携带：复制选中的字体文件到工作目录，让 subtitles 滤镜的 fontsdir=. 直接读到
                string fontFileInTemp = EnsureFontInTempDir(options.FontFilePath);
                // 片头歌名用了另一套字体时，它也要一起放进 fontsdir，否则 libass 回落到默认字体
                if (!string.IsNullOrEmpty(options.TitleFontFilePath) &&
                    !string.Equals(options.TitleFontFilePath, options.FontFilePath, StringComparison.OrdinalIgnoreCase))
                    EnsureFontInTempDir(options.TitleFontFilePath);

                // 4. 选择编码器：先试硬件（NVENC/QSV），失败自动回落 CPU，并尝试多线程
                bool isH265 = string.Equals(options.VideoCodec, "libx265", StringComparison.OrdinalIgnoreCase);
                bool soft = options.SoftSubtitleMkv;
                bool copyVideo = soft && !needScale && !(options.WatermarkEnabled && File.Exists(options.WatermarkPath));

                string encArgs = "-c:v copy";
                if (!copyVideo)
                {
                    Report(6, "正在检测编码器（硬件加速自动探测）...");
                    encArgs = PickEncoder(isH265, options.Crf, options.Preset, options.UseHardwareAcceleration);
                }

                // 5. 组装输入 / 滤镜 / 映射
                string wmPath = options.WatermarkEnabled ? options.WatermarkPath : "";
                bool useWm = !string.IsNullOrEmpty(wmPath) && File.Exists(wmPath);

                StringBuilder inputs = new StringBuilder();
                inputs.Append("-y -i \"" + videoPath + "\"");
                int nextIdx = 1;
                int subIdx = -1;
                if (soft)
                {
                    inputs.Append(" -f ass -i \"subtitle.ass\"");
                    subIdx = nextIdx++;
                }
                int wmIdx = -1;
                if (useWm)
                {
                    inputs.Append(" -i \"" + wmPath.Replace('\\', '/') + "\"");   // -i 直接用正斜杠路径，无需滤镜转义
                    wmIdx = nextIdx++;
                }

                // 滤镜链：缩放/补边 → 水印 → 烧录字幕
                List<string> chain = new List<string>();
                string cur = "0:v";
                bool hasFilter = needScale || useWm || !soft;
                if (needScale)
                {
                    // 只做横屏：等比缩放后补黑边，不变形、不裁画面
                    chain.Add("[0:v]scale=" + tw + ":" + th + ":force_original_aspect_ratio=decrease,pad=" + tw + ":" + th + ":(ow-iw)/2:(oh-ih)/2:color=black[s0]");
                    cur = "s0";
                }
                if (useWm)
                {
                    int wmW = Math.Max(16, (int)(tw * Math.Max(5, Math.Min(80, options.WatermarkWidthPercent)) / 100.0));
                    // 高度：填了百分比就按画面高度算（可与宽度不成比例），没填才回到原图宽高比
                    int hPct = Math.Max(0, Math.Min(100, options.WatermarkHeightPercent));
                    string scaleArg;
                    if (hPct > 0)
                    {
                        int wmH = Math.Max(16, (int)(th * hPct / 100.0));
                        scaleArg = wmW + ":" + wmH;
                    }
                    else
                    {
                        scaleArg = wmW + ":-1";
                    }
                    double alpha = Math.Max(0, Math.Min(100, options.WatermarkOpacity)) / 100.0;
                    chain.Add("[" + wmIdx + ":v]scale=" + scaleArg + ",format=rgba,colorchannelmixer=aa=" + alpha.ToString("0.00", CultureInfo.InvariantCulture) + "[wm]");
                    string x, y;
                    if (options.WatermarkFreePosition)
                    {
                        // 自由位置：百分比换算成"可移动范围"内的表达式，保证水印不会被推出画面
                        int xp = Math.Max(0, Math.Min(100, options.WatermarkXPercent));
                        int yp = Math.Max(0, Math.Min(100, options.WatermarkYPercent));
                        x = "(W-w)*" + ((double)xp / 100.0).ToString("0.###", CultureInfo.InvariantCulture);
                        y = "(H-h)*" + ((double)yp / 100.0).ToString("0.###", CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        WatermarkOverlayXY(options.WatermarkPosition, out x, out y);
                    }
                    chain.Add("[" + cur + "][wm]overlay=" + x + ":" + y + "[w1]");
                    cur = "w1";
                }
                if (!soft)
                {
                    chain.Add("[" + cur + "]subtitles=subtitle.ass:fontsdir=.[vout]");
                    cur = "vout";
                }
                else if (hasFilter)
                {
                    chain.Add("[" + cur + "]null[vout]");
                    cur = "vout";
                }

                string filterPart = "";
                if (chain.Count > 0)
                {
                    filterPart = " -filter_complex \"" + string.Join(";", chain.ToArray()) + "\"";
                }

                // 输出映射
                StringBuilder map = new StringBuilder();
                if (hasFilter) map.Append(" -map \"[" + cur + "]\"");
                else map.Append(" -map 0:v:0");
                map.Append(" -map 0:a?");

                StringBuilder tail = new StringBuilder();
                if (soft)
                {
                    map.Append(" -map " + subIdx);
                    tail.Append(" -c:s copy");
                    tail.Append(" -metadata:s:s:0 language=chi");
                    tail.Append(" -metadata:s:s:0 title=\"卡拉OK\"");
                    tail.Append(" -disposition:s:0 default");
                    if (!string.IsNullOrEmpty(fontFileInTemp))
                        tail.Append(" -attach \"" + fontFileInTemp.Replace('\\', '/') + "\" -metadata:s:t:0 mimetype=application/x-truetype-font");
                }
                tail.Append(" -c:a copy");
                if (isH265 && !copyVideo && outputPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                    tail.Append(" -tag:v hvc1");
                if (outputPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                    tail.Append(" -movflags +faststart");

                string args = inputs.ToString() + filterPart + map.ToString() + " " + encArgs +
                              tail.ToString() + " -progress pipe:1 -nostats \"" + outputPath + "\"";

                // 6. 调用 ffmpeg
                string modeText = soft ? "MKV 内嵌字幕（不烧录）" : "烧录字幕";
                Report(8, "正在调用 ffmpeg 合成（" + modeText + "，编码 " + encArgs + "）...");
                File.WriteAllText(Path.Combine(TempDir, "last_cmd.txt"), args, Encoding.Default);

                Process p = new Process();
                p.StartInfo.FileName = FfmpegPath;
                p.StartInfo.Arguments = args;
                p.StartInfo.WorkingDirectory = TempDir;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.CreateNoWindow = true;

                StringBuilder errorLog = new StringBuilder();
                double lastProgress = 8;

                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (string.IsNullOrEmpty(e.Data)) return;
                    if (e.Data.StartsWith("out_time_ms="))
                    {
                        double us;
                        if (double.TryParse(e.Data.Substring(12), out us))
                        {
                            double ms = us / 1000.0;
                            int percent = durationMs > 0 ? (int)(ms / durationMs * 100) : 0;
                            if (percent > 100) percent = 100;
                            if (percent < 0) percent = 0;
                            if (percent > lastProgress)
                            {
                                lastProgress = percent;
                                Report(percent, "正在合成... " + percent + "%");
                            }
                        }
                    }
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        if (errorLog.Length > 4000) errorLog.Remove(0, 1000);
                        errorLog.AppendLine(e.Data);
                    }
                };

                p.Start();
                ChildProc.Add(p);          // 登记后「强行停止」能直接杀掉这次编码
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                p.WaitForExit(3000);
                ChildProc.Remove(p);

                if (p.ExitCode != 0)
                {
                    Fail("ffmpeg 合成失败，退出码 " + p.ExitCode + "。\n错误信息（末尾）：\n" + Tail(errorLog.ToString(), 600));
                    return;
                }

                if (File.Exists(outputPath))
                {
                    Report(100, "合成完成！输出：" + outputPath);
                    string note = LastEncoderNote;
                    if (Completed != null) Completed(true, "合成完成！\n输出文件：\n" + outputPath + (string.IsNullOrEmpty(note) ? "" : "\n\n编码：" + note));
                }
                else
                {
                    Fail("ffmpeg 未生成输出文件");
                }
            }
            catch (Exception ex)
            {
                Fail("导出异常：" + ex.Message);
            }
        }

        /// <summary>按预设算目标画面尺寸</summary>
        public static void ComputeTargetSize(int srcW, int srcH, OutputSizeMode mode, out int w, out int h)
        {
            switch (mode)
            {
                case OutputSizeMode.Hd1080: w = 1920; h = 1080; return;
                case OutputSizeMode.Hd720: w = 1280; h = 720; return;
                case OutputSizeMode.Hd480: w = 854; h = 480; return;
                default: w = srcW; h = srcH; return;
            }
        }

        private static void WatermarkOverlayXY(WatermarkPos pos, out string x, out string y)
        {
            const int m = 24;
            switch (pos)
            {
                case WatermarkPos.TopLeft: x = m.ToString(); y = m.ToString(); return;
                case WatermarkPos.TopCenter: x = "(W-w)/2"; y = m.ToString(); return;
                case WatermarkPos.TopRight: x = "W-w-" + m; y = m.ToString(); return;
                case WatermarkPos.MiddleLeft: x = m.ToString(); y = "(H-h)/2"; return;
                case WatermarkPos.Center: x = "(W-w)/2"; y = "(H-h)/2"; return;
                case WatermarkPos.MiddleRight: x = "W-w-" + m; y = "(H-h)/2"; return;
                case WatermarkPos.BottomLeft: x = m.ToString(); y = "H-h-" + m; return;
                case WatermarkPos.BottomCenter: x = "(W-w)/2"; y = "H-h-" + m; return;
                default: x = "W-w-" + m; y = "H-h-" + m; return;
            }
        }

        /// <summary>滤镜里的路径转义：Windows 反斜杠→正斜杠，冒号/空格转义</summary>
        public static string EscapeFilterPath(string path)
        {
            string s = path.Replace('\\', '/');
            s = s.Replace(":", "\\:");   // ffmpeg 滤镜转义（在 -filter_complex 里用）
            s = s.Replace("'", "\\'");
            return s;
        }

        /// <summary>
        /// 选择视频编码器参数：优先硬件（NVENC → QSV），逐项实测能否真的编码，
        /// 都不行回落 libx264/libx265；CPU 编码时尝试 -threads 0（多线程），该参数不支持则去掉。
        /// </summary>
        private string PickEncoder(bool isH265, int crf, string preset, bool allowHardware)
        {
            LastEncoderNote = "";
            List<string> candidates = new List<string>();
            if (allowHardware)
            {
                candidates.Add(isH265 ? "hevc_nvenc" : "h264_nvenc");
                candidates.Add(isH265 ? "hevc_qsv" : "h264_qsv");
            }
            candidates.Add(isH265 ? "libx265" : "libx264");

            foreach (string enc in candidates)
            {
                bool threadsOk = false;
                string args;
                if (enc.EndsWith("_nvenc", StringComparison.OrdinalIgnoreCase))
                {
                    args = "-c:v " + enc + " -preset p4 -rc vbr -cq " + crf + " -b:v 0 -pix_fmt yuv420p";
                    if (CanEncode(enc, args, false))
                    {
                        LastEncoderNote = enc + "（GPU 硬件编码）";
                        return args;
                    }
                    continue;
                }
                if (enc.EndsWith("_qsv", StringComparison.OrdinalIgnoreCase))
                {
                    args = "-c:v " + enc + " -global_quality " + crf + " -pix_fmt nv12";
                    if (CanEncode(enc, args, false))
                    {
                        LastEncoderNote = enc + "（Intel QSV 硬件编码）";
                        return args;
                    }
                    continue;
                }

                // CPU 编码：先带多线程参数实测，不支持再去掉
                string cpuPix = isH265 ? "yuv420p10le" : "yuv420p";
                string cpuArgs = "-c:v " + enc + " -preset " + preset + " -crf " + crf + " -pix_fmt " + cpuPix;
                if (CanEncode(enc, cpuArgs, true))
                {
                    threadsOk = true;
                }
                else if (CanEncode(enc, cpuArgs, false))
                {
                    threadsOk = false;
                }
                else
                {
                    continue;
                }
                LastEncoderNote = enc + "（CPU 编码" + (threadsOk ? "，多线程" : "") + "）";
                return cpuArgs + (threadsOk ? " -threads 0" : "");
            }

            // 理论上到不了这里；兜底 libx264 无多线程
            LastEncoderNote = "libx264（CPU 编码）";
            return "-c:v libx264 -preset " + preset + " -crf " + crf + " -pix_fmt yuv420p";
        }

        /// <summary>实测某编码器能否在本机跑通（0.3 秒纯色帧），结果缓存</summary>
        private bool CanEncode(string encoder, string encArgs, bool withThreads)
        {
            string key = encoder + "|" + withThreads;
            lock (_cacheLock)
            {
                if (_encoderCache.ContainsKey(key)) return _encoderCache[key];
            }
            bool ok = false;
            try
            {
                string args = "-hide_banner -loglevel error -f lavfi -i color=c=black:s=320x240:d=0.3 " + encArgs +
                              (withThreads ? " -threads 0" : "") + " -f null -";
                Process p = new Process();
                p.StartInfo.FileName = FfmpegPath;
                p.StartInfo.Arguments = args;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                if (!p.WaitForExit(15000))
                {
                    try { p.Kill(); } catch { }
                }
                ok = p.ExitCode == 0;
            }
            catch { ok = false; }
            lock (_cacheLock) { _encoderCache[key] = ok; }
            return ok;
        }

        /// <summary>字幕字体文件名（随程序携带，位于程序目录 fonts\\）</summary>
        public const string FontFileName = "AlibabaPuHuiTi-3-55-Regular.ttf";

        /// <summary>
        /// 把字体复制到临时目录（供 subtitles 滤镜 fontsdir=. 读取）；返回临时目录里的字体完整路径。
        /// fontPath 为空时用程序自带字体。
        /// </summary>
        public string EnsureFontInTempDir(string fontPath)
        {
            try
            {
                Directory.CreateDirectory(TempDir);
                string src = string.IsNullOrEmpty(fontPath) ? AppPaths.Combine("fonts", FontFileName) : fontPath;
                if (!File.Exists(src)) return null;
                string dst = Path.Combine(TempDir, Path.GetFileName(src));
                FileInfo si = new FileInfo(src);
                FileInfo di = File.Exists(dst) ? new FileInfo(dst) : null;
                if (di == null || di.Length != si.Length || di.LastWriteTimeUtc < si.LastWriteTimeUtc)
                    File.Copy(src, dst, true);
                return dst;
            }
            catch
            {
                return null;   // 字体复制失败不影响合成（libass 会回退到系统字体）
            }
        }

        /// <summary>
        /// 抓取视频某一时刻的一帧存成 JPG（水印效果预览的底图）。成功返回输出文件路径，失败返回 null。
        /// 用 -ss 放在 -i 前面走快速定位；定位点超出视频时长时自动退回第 0 秒再抓一次。
        /// </summary>
        public static string CaptureFrame(string ffmpegPath, string videoPath, long timeMs, string outPath)
        {
            try
            {
                if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath)) return null;
                if (string.IsNullOrEmpty(videoPath) || !File.Exists(videoPath)) return null;
                if (string.IsNullOrEmpty(outPath)) return null;
                if (timeMs < 0) timeMs = 0;

                // 先按指定时间点抓，抓不到（超出时长/关键帧问题）再从头抓
                if (RunCaptureFrame(ffmpegPath, videoPath, timeMs, outPath)) return outPath;
                if (timeMs > 0 && RunCaptureFrame(ffmpegPath, videoPath, 0, outPath)) return outPath;
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static bool RunCaptureFrame(string ffmpegPath, string videoPath, long timeMs, string outPath)
        {
            try
            {
                string sec = (timeMs / 1000.0).ToString("0.000", CultureInfo.InvariantCulture);
                string args = "-hide_banner -loglevel error -ss " + sec + " -i \"" + videoPath + "\"" +
                              " -frames:v 1 -vf scale=640:-2 -q:v 4 -y \"" + outPath + "\"";

                Process p = new Process();
                p.StartInfo.FileName = ffmpegPath;
                p.StartInfo.Arguments = args;
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                if (!p.WaitForExit(15000))
                {
                    try { p.Kill(); } catch { }
                    return false;
                }
                return p.ExitCode == 0 && File.Exists(outPath) && new FileInfo(outPath).Length > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>ffprobe 探测视频宽度/高度/时长（毫秒）</summary>
        public bool ProbeVideo(string videoPath, out int width, out int height, out double durationMs)
        {
            width = 0; height = 0; durationMs = 0;
            try
            {
                if (!File.Exists(FfprobePath)) return false;

                Process p = new Process();
                p.StartInfo.FileName = FfprobePath;
                p.StartInfo.Arguments = "-v error -select_streams v:0 -show_entries stream=width,height -of csv=p=0 \"" + videoPath + "\"";
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                string size = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                string[] parts = size.Split(',');
                if (parts.Length >= 2 && int.TryParse(parts[0].Trim(), out width) && int.TryParse(parts[1].Trim(), out height))
                {
                    Process p2 = new Process();
                    p2.StartInfo.FileName = FfprobePath;
                    p2.StartInfo.Arguments = "-v error -show_entries format=duration -of csv=p=0 \"" + videoPath + "\"";
                    p2.StartInfo.UseShellExecute = false;
                    p2.StartInfo.RedirectStandardOutput = true;
                    p2.StartInfo.RedirectStandardError = true;
                    p2.StartInfo.CreateNoWindow = true;
                    p2.Start();
                    string dur = p2.StandardOutput.ReadToEnd().Trim();
                    p2.WaitForExit();
                    double sec;
                    if (double.TryParse(dur, out sec)) durationMs = sec * 1000;
                    return true;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private void Report(int percent, string message)
        {
            if (ProgressChanged != null) ProgressChanged(percent, message);
        }

        private void Fail(string message)
        {
            if (Completed != null) Completed(false, message);
        }

        private static string Tail(string text, int maxChars)
        {
            if (text.Length <= maxChars) return text;
            return text.Substring(text.Length - maxChars);
        }
    }
}
