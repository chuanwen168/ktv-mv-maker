using System;
using System.Diagnostics;
using System.IO;

namespace KTV_MV_maker
{
    /// <summary>
    /// 伴奏分离流水线（供「伴奏分离队列」调用）：
    /// 分离人声 / 伴奏 →（勾选时）合成双音轨视频 →（勾选时）伴奏先转 AAC。
    /// 合成视频时音轨1 = 原唱（取自源文件），音轨2 = 伴奏；不合成时只输出两个 wav。
    /// </summary>
    public static class SepPipeline
    {
        /// <summary>
        /// 跑一条伴奏分离任务。report(percent 0-100, 说明) 在各阶段被调用。
        /// muxVideo=false → 只输出「源文件名_Instrumental.wav / _Vocals.wav」；
        /// convertAac 只在合成双音轨时有效（false = 封装时直接编码伴奏，不单独转 AAC）。
        /// 成功返回 true，失败原因通过 error 带回。
        /// </summary>
        public static bool Run(string ffmpegPath, string inputPath, string outPath, string sepModel,
                               int aacBitrate, bool denoise, bool useVocalsAsInst, bool muxVideo, bool convertAac,
                               string jobTmpDir, Action<int, string> report, out string error)
        {
            error = "";
            string ffprobe = Path.Combine(Path.GetDirectoryName(ffmpegPath), "ffprobe.exe");

            try
            {
                if (!File.Exists(inputPath)) { error = "源文件不存在"; return false; }
                if (!File.Exists(ffmpegPath)) { error = "未找到 ffmpeg.exe"; return false; }
                if (string.IsNullOrEmpty(sepModel)) { error = "没有选择分离模型"; return false; }
                if (aacBitrate <= 0) aacBitrate = 128;

                try { if (Directory.Exists(jobTmpDir)) Directory.Delete(jobTmpDir, true); } catch { }
                Directory.CreateDirectory(jobTmpDir);

                // ---------- 1. 分离伴奏 ----------
                if (report != null) report(1, "分离伴奏…");
                SepJob sep = new SepJob(inputPath, sepModel, jobTmpDir, denoise);
                sep.Progress += delegate(int done, int total)
                {
                    if (report == null) return;
                    int p = total <= 0 ? 1 : (int)(1 + done * (muxVideo ? 59.0 : 95.0) / total);
                    report(p, "分离伴奏 " + done + "/" + total + " 段");
                };
                SepJobResult sr = sep.Run();
                if (!sr.Ok)
                {
                    error = "伴奏分离失败：" + Short(sr.Error);
                    return false;
                }

                string instPath = sr.Instrumental;
                string vocPath = sr.Vocals;
                if (string.IsNullOrEmpty(instPath) || !File.Exists(instPath))
                {
                    error = "伴奏分离没有生成伴奏音频文件";
                    return false;
                }

                // ---------- 2a. 不合成视频：把伴奏 / 人声 wav 放到输出目录 ----------
                if (!muxVideo)
                {
                    string dir = "";
                    if (!string.IsNullOrEmpty(outPath)) dir = Path.GetDirectoryName(outPath);
                    if (string.IsNullOrEmpty(dir)) dir = Path.GetDirectoryName(inputPath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

                    string baseName = Path.GetFileNameWithoutExtension(inputPath);
                    string instOut = Path.Combine(dir, baseName + "_Instrumental.wav");
                    string vocOut = Path.Combine(dir, baseName + "_Vocals.wav");

                    if (!MoveFile(instPath, instOut, out error)) return false;
                    if (!string.IsNullOrEmpty(vocPath) && File.Exists(vocPath))
                    {
                        string vocErr;
                        if (!MoveFile(vocPath, vocOut, out vocErr)) { error = vocErr; return false; }
                    }

                    try { if (Directory.Exists(jobTmpDir)) Directory.Delete(jobTmpDir, true); } catch { }
                    if (report != null) report(100, "已分离：" + Path.GetFileName(instOut) + " / " + Path.GetFileName(vocOut));
                    return true;
                }

                // ---------- 2b. 音轨2 的伴奏：勾选了「转 AAC」才单独转码 ----------
                string audioForMux = instPath;
                if (convertAac)
                {
                    if (report != null) report(62, "伴奏转 AAC " + aacBitrate + " kbps…");
                    string aacPath = Path.Combine(jobTmpDir, "instrumental.m4a");
                    string ferr;
                    string aacArgs = "-y -v error -i \"" + instPath + "\" -vn -c:a aac -b:a " + aacBitrate + "k"
                                   + " -ar 44100 -ac 2 \"" + aacPath + "\"";
                    if (!RunFfmpeg(ffmpegPath, aacArgs, out ferr) || !File.Exists(aacPath))
                    {
                        error = "伴奏转 AAC 失败：" + Short(ferr);
                        return false;
                    }
                    audioForMux = aacPath;
                }

                // ---------- 3. 合成双音轨（1 原唱 / 2 伴奏） ----------
                if (report != null) report(72, "合成双音轨（1 原唱 / 2 伴奏）…");
                bool srcHasAudio = DualAudioMux.HasStream(ffprobe, inputPath, "a:0");
                string muxErr;
                if (!DualAudioMux.Mux(ffmpegPath, ffprobe, inputPath, audioForMux, outPath, out muxErr))
                {
                    error = muxErr;
                    return false;
                }

                try { if (Directory.Exists(jobTmpDir)) Directory.Delete(jobTmpDir, true); } catch { }
                if (report != null)
                    report(100, srcHasAudio ? "双音轨：1 原唱 / 2 伴奏" : "源文件没有音轨，只写入伴奏轨");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>把文件挪到目标位置（已存在则覆盖），跨盘时退回「复制 + 删除」</summary>
        private static bool MoveFile(string src, string dst, out string error)
        {
            error = "";
            try
            {
                if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                    return true;
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(src, dst);
                return true;
            }
            catch
            {
                try
                {
                    File.Copy(src, dst, true);
                    try { File.Delete(src); } catch { }
                    return true;
                }
                catch (Exception ex2)
                {
                    error = "写出分离结果失败：" + ex2.Message;
                    return false;
                }
            }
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