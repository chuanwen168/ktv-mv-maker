using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace KTV_MV_maker
{
    /// <summary>
    /// 双音轨封装：音轨1 = 源文件的原唱音轨（直接取自源文件），音轨2 = 已转成 AAC 的伴奏。
    /// 画面直接复制（不重新编码）；源文件没有音轨时只写伴奏一条轨。
    /// 视频源 → mp4；音频源 → m4a（同样是两条音轨）。
    /// </summary>
    public static class DualAudioMux
    {
        /// <summary>
        /// 把源文件 + 伴奏（AAC 或 wav 都行）封装成双音轨文件。成功返回 true，失败原因通过 error 带回。
        /// 伴奏能直接放进容器就复制，放不进去（如 wav）就在封装时编码。
        /// </summary>
        public static bool Mux(string ffmpegPath, string ffprobePath, string sourcePath, string accompanimentPath,
                               string outPath, out string error)
        {
            error = "";
            try
            {
                if (!File.Exists(sourcePath)) { error = "源文件不存在：" + sourcePath; return false; }
                if (!File.Exists(accompanimentPath)) { error = "伴奏文件不存在：" + accompanimentPath; return false; }
                if (!File.Exists(ffmpegPath)) { error = "未找到 ffmpeg.exe：" + ffmpegPath; return false; }

                bool hasProbe = File.Exists(ffprobePath);
                bool hasVideo = hasProbe ? HasStream(ffprobePath, sourcePath, "v:0") : SeparatorEngine.IsVideo(sourcePath);
                bool srcHasAudio = hasProbe ? HasStream(ffprobePath, sourcePath, "a:0") : true;
                string srcAudioCodec = (hasProbe && srcHasAudio) ? CodecOf(ffprobePath, sourcePath, "a:0") : "";
                string accCodec = hasProbe ? CodecOf(ffprobePath, accompanimentPath, "a:0") : "aac";

                string ext = Path.GetExtension(outPath);
                if (string.IsNullOrEmpty(ext)) ext = hasVideo ? ".mp4" : ".m4a";
                string outDir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
                string tmpOut = outPath + ".part" + ext;

                StringBuilder sb = new StringBuilder();
                sb.Append("-y -v error -i \"").Append(sourcePath).Append("\" -i \"").Append(accompanimentPath).Append("\" ");
                if (hasVideo) sb.Append("-map 0:v:0 ");
                if (srcHasAudio) sb.Append("-map 0:a:0 ");
                sb.Append("-map 1:a:0 ");
                if (hasVideo) sb.Append("-c:v copy ");

                if (srcHasAudio)
                {
                    // 音轨1 原唱：源音轨能直接放进容器就复制，放不进去才转 AAC（内容不变，只是重新编码）
                    sb.Append(CanCopyAudio(srcAudioCodec) ? "-c:a:0 copy " : "-c:a:0 aac -b:a:0 192k ");
                    // 音轨2 伴奏：已经是 AAC 就复制，wav 之类就在封装时编码
                    sb.Append(CanCopyAudio(accCodec) ? "-c:a:1 copy " : "-c:a:1 aac ");
                    // mp4 不保存 per-stream title，播放器读的是 handler_name，两个都写
                    sb.Append("-metadata:s:a:0 title=\"原唱\" -metadata:s:a:0 handler_name=\"原唱\" -metadata:s:a:0 language=chi -disposition:a:0 default ");
                    sb.Append("-metadata:s:a:1 title=\"伴奏\" -metadata:s:a:1 handler_name=\"伴奏\" -metadata:s:a:1 language=chi -disposition:a:1 0 ");
                }
                else
                {
                    sb.Append(CanCopyAudio(accCodec) ? "-c:a:0 copy " : "-c:a:0 aac ");
                    sb.Append("-metadata:s:a:0 title=\"伴奏\" -metadata:s:a:0 handler_name=\"伴奏\" -metadata:s:a:0 language=chi -disposition:a:0 default ");
                }
                sb.Append("-movflags +faststart \"").Append(tmpOut).Append("\"");

                string ferr;
                if (!RunFfmpeg(ffmpegPath, sb.ToString(), out ferr) || !File.Exists(tmpOut))
                {
                    error = "封装双音轨失败：" + Short(ferr);
                    try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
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
                    try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>源文件有没有这条流（kind 形如 a:0 / v:0）；没有 ffprobe 时按扩展名判断</summary>
        public static bool HasStream(string ffprobePath, string path, string kind)
        {
            string outp = Probe(ffprobePath, "-v error -select_streams " + kind + " -show_entries stream=index -of csv=p=0 \"" + path + "\"");
            return outp.Trim().Length > 0;
        }

        private static string CodecOf(string ffprobePath, string path, string kind)
        {
            return Probe(ffprobePath, "-v error -select_streams " + kind + " -show_entries stream=codec_name -of csv=p=0 \"" + path + "\"").Trim();
        }

        private static string Probe(string ffprobePath, string args)
        {
            try
            {
                if (!File.Exists(ffprobePath)) return "";
                Process p = new Process();
                p.StartInfo.FileName = ffprobePath;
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

        /// <summary>这些音频编码可以原样放进 mp4 / m4a（不用重编码）</summary>
        private static bool CanCopyAudio(string codec)
        {
            if (string.IsNullOrEmpty(codec)) return false;
            codec = codec.ToLowerInvariant();
            return codec == "aac" || codec == "mp3" || codec == "ac3" || codec == "eac3" || codec == "alac";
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
                ChildProc.Add(p);          // 登记后队列「强行停止」能直接结束它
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