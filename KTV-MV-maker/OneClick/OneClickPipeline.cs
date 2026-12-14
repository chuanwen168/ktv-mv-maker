using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace KTV_MV_maker
{
    /// <summary>
    /// 一键制作流水线（供任务队列调用）：分离伴奏 → 伴奏转 AAC → 烧双排歌词 → 双音轨封装。
    /// 输出 mp4：音轨1 = 原唱，音轨2 = 伴奏。
    /// 参数由主界面传进来的快照决定（字号/颜色/字体/偏移/水印/分辨率…），这里不再做交互。
    /// </summary>
    public static class OneClickPipeline
    {
        /// <summary>
        /// 跑一条一键制作任务。report(percent 0-100, 说明) 会在各阶段被调用。
        /// 成功返回 true，失败通过 error 带回原因。
        /// </summary>
        public static bool Run(string ffmpegPath, string videoPath, string lyricPath, string outPath,
                               string sepModel, int aacBitrate, bool denoise, bool useVocalsAsInst, ExportOptions options,
                               string jobTmpDir, Action<int, string> report, out string error)
        {
            error = "";
            string ffprobe = Path.Combine(Path.GetDirectoryName(ffmpegPath), "ffprobe.exe");

            try
            {
                if (!File.Exists(videoPath)) { error = "视频文件不存在"; return false; }
                if (string.IsNullOrEmpty(lyricPath) || !File.Exists(lyricPath)) { error = "缺少歌词文件"; return false; }
                if (!File.Exists(ffmpegPath)) { error = "未找到 ffmpeg.exe"; return false; }

                // 歌词：加密 KRC 走插件解密
                string plain = KrcDecoderLoader.LoadPlainText(lyricPath);
                KrcLyrics lyrics = KrcParser.Parse(plain);
                if (lyrics == null || lyrics.Lines.Count == 0)
                {
                    error = "歌词解析后没有任何句子：" + Path.GetFileName(lyricPath);
                    return false;
                }
                lyrics.FillMissingInfoFromFileName(videoPath);

                try { if (Directory.Exists(jobTmpDir)) Directory.Delete(jobTmpDir, true); } catch { }
                Directory.CreateDirectory(jobTmpDir);

                // ---------- 1. 分离伴奏 ----------
                report(1, "分离伴奏…");
                SepJob sep = new SepJob(videoPath, sepModel, jobTmpDir, denoise);
                sep.Progress += delegate(int done, int total)
                {
                    int p = total <= 0 ? 1 : (int)(1 + done * 43.0 / total);
                    report(p, "分离伴奏 " + done + "/" + total + " 段");
                };
                SepJobResult sr = sep.Run();
                if (!sr.Ok)
                {
                    error = "伴奏分离失败：" + Short(sr.Error);
                    return false;
                }
                // 音轨2 用哪个文件当伴奏：默认模型输出的伴奏文件；
                // 某些模型会把两条输出写反，确认框里可以改成用“人声文件”。
                string instPath = useVocalsAsInst ? sr.Vocals : sr.Instrumental;
                string otherPath = useVocalsAsInst ? sr.Instrumental : sr.Vocals;
                if (string.IsNullOrEmpty(instPath) || !File.Exists(instPath)) instPath = otherPath;   // 兜底：另一个文件在就用它
                if (string.IsNullOrEmpty(instPath) || !File.Exists(instPath))
                {
                    error = "伴奏分离没有生成可用音频文件";
                    return false;
                }

                // ---------- 2. 伴奏转 AAC ----------
                report(45, "伴奏转 AAC " + aacBitrate + " kbps…");
                string aacPath = Path.Combine(jobTmpDir, "instrumental.m4a");
                string aacArgs = "-y -v error -i \"" + instPath + "\" -vn -c:a aac -b:a " + aacBitrate + "k"
                               + " -ar 44100 -ac 2 \"" + aacPath + "\"";
                string ferr;
                if (!RunFfmpeg(ffmpegPath, aacArgs, out ferr) || !File.Exists(aacPath))
                {
                    error = "伴奏转 AAC 失败：" + Short(ferr);
                    return false;
                }

                // ---------- 3. 烧录双排歌词 ----------
                report(55, "烧录双排歌词…");
                ExportOptions opt = CloneOptions(options);
                opt.SoftSubtitleMkv = false;          // 一键制作固定烧录
                opt.ContainerExt = ".mp4";
                string subPath = Path.Combine(jobTmpDir, "sub.mp4");

                MvExporter ex = new MvExporter();
                ex.FfmpegPath = ffmpegPath;
                ex.FfprobePath = ffprobe;
                ex.TempDir = Path.Combine(jobTmpDir, "exp");

                ManualResetEvent finished = new ManualResetEvent(false);
                bool ok = false;
                string msg = "";
                ex.ProgressChanged = delegate(int percent, string text)
                {
                    int p = 55 + (int)(percent * 0.35);
                    if (p > 90) p = 90;
                    report(p, text);
                };
                ex.Completed = delegate(bool success, string text)
                {
                    ok = success; msg = text; finished.Set();
                };
                ex.Export(videoPath, lyrics, subPath, opt);
                finished.WaitOne();

                if (!ok || !File.Exists(subPath))
                {
                    error = "烧录歌词失败：" + Short(msg);
                    return false;
                }

                // ---------- 4. 双音轨封装 ----------
                report(90, "封装双音轨（1 原唱 / 2 伴奏）…");
                bool srcHasAudio = HasAudio(ffprobe, videoPath);
                string outDir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
                string tmpOut = outPath + ".part.mp4";

                StringBuilder mux = new StringBuilder();
                mux.Append("-y -v error -i \"").Append(subPath).Append("\" -i \"").Append(aacPath).Append("\" -map 0:v:0 ");
                if (srcHasAudio) mux.Append("-map 0:a:0 ");
                mux.Append("-map 1:a:0 -c:v copy -c:a copy ");
                if (srcHasAudio)
                {
                    // mp4 不保存 per-stream title，播放器读的是 handler_name，两个都写
                    mux.Append("-metadata:s:a:0 title=\"原唱\" -metadata:s:a:0 handler_name=\"原唱\" -metadata:s:a:0 language=chi -disposition:a:0 default ");
                    mux.Append("-metadata:s:a:1 title=\"伴奏\" -metadata:s:a:1 handler_name=\"伴奏\" -metadata:s:a:1 language=chi -disposition:a:1 0 ");
                }
                else
                {
                    mux.Append("-metadata:s:a:0 title=\"伴奏\" -metadata:s:a:0 handler_name=\"伴奏\" -metadata:s:a:0 language=chi -disposition:a:0 default ");
                }
                mux.Append("-movflags +faststart \"").Append(tmpOut).Append("\"");

                if (!RunFfmpeg(ffmpegPath, mux.ToString(), out ferr) || !File.Exists(tmpOut))
                {
                    error = "封装双音轨失败：" + Short(ferr);
                    return false;
                }
                try
                {
                    if (File.Exists(outPath)) File.Delete(outPath);
                    File.Move(tmpOut, outPath);
                }
                catch (Exception exMove)
                {
                    error = "写入输出文件失败：" + exMove.Message;
                    return false;
                }

                try { if (Directory.Exists(jobTmpDir)) Directory.Delete(jobTmpDir, true); } catch { }
                report(100, srcHasAudio ? "双音轨：1 原唱 / 2 伴奏" : "源视频无音轨，只写入伴奏轨");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>参数快照（任务之间互不影响）</summary>
        public static ExportOptions CloneOptions(ExportOptions s)
        {
            if (s == null) s = new ExportOptions();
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
            o.TimeOffsetMs = s.TimeOffsetMs;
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
            o.WatermarkOpacity = s.WatermarkOpacity;
            return o;
        }

        /// <summary>源视频有没有音轨（没有时音轨1 只能放伴奏）</summary>
        public static bool HasAudio(string ffprobePath, string videoPath)
        {
            try
            {
                if (!File.Exists(ffprobePath)) return true;
                Process p = new Process();
                p.StartInfo.FileName = ffprobePath;
                p.StartInfo.Arguments = "-v error -select_streams a:0 -show_entries stream=index -of csv=p=0 \"" + videoPath + "\"";
                p.StartInfo.UseShellExecute = false;
                p.StartInfo.RedirectStandardOutput = true;
                p.StartInfo.RedirectStandardError = true;
                p.StartInfo.CreateNoWindow = true;
                p.Start();
                string outp = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                return outp.Length > 0;
            }
            catch { return true; }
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
                ChildProc.Add(p);          // 登记后「强行停止」能直接杀掉
                p.StandardOutput.ReadToEnd();
                error = p.StandardError.ReadToEnd();
                p.WaitForExit();
                ChildProc.Remove(p);
                if (p.ExitCode != 0 && string.IsNullOrEmpty(error)) error = "ffmpeg 退出码 " + p.ExitCode;
                return p.ExitCode == 0;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string Short(string s)
        {
            if (string.IsNullOrEmpty(s)) return "未知原因";
            s = s.Trim();
            if (s.Length > 400) s = s.Substring(s.Length - 400);
            return s;
        }
    }
}