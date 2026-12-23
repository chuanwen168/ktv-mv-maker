using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace KTV_MV_maker
{
    /// <summary>一个可用的分离模型（下拉项）</summary>
    public class SepModelInfo
    {
        public string FileName;   // 模型文件名（传给引擎）
        public string Display;    // 下拉里显示的名字
        public bool Swapped;      // true = 该模型输出的 Instrumental / Vocals 是反的

        public override string ToString() { return Display; }
    }

    /// <summary>
    /// 伴奏 / 人声分离引擎（离线，不依赖 UVR 安装）。
    /// 引擎放在 程序目录\plugins\separator\，模型放在 plugins\separator\models\。
    /// 换一台没装 UVR 的电脑，把整个程序目录拷过去就能用。
    /// </summary>
    public static class SeparatorEngine
    {
        /// <summary>引擎目录</summary>
        public static string EngineDir { get { return AppPaths.Combine("plugins", "separator"); } }

        /// <summary>模型目录</summary>
        public static string ModelDir { get { return Path.Combine(EngineDir, "models"); } }

        /// <summary>打包后的独立引擎（PyInstaller 单文件/单目录）</summary>
        private static string PackedExe { get { return Path.Combine(EngineDir, "separator.exe"); } }

        /// <summary>开发模式：引擎目录里放 python.exe + sep_engine.py</summary>
        private static string DevPython { get { return Path.Combine(EngineDir, "python.exe"); } }
        private static string DevScript { get { return Path.Combine(EngineDir, "sep_engine.py"); } }

        public static bool IsDevMode
        {
            get { return !File.Exists(PackedExe) && File.Exists(DevPython) && File.Exists(DevScript); }
        }

        /// <summary>引擎是否就绪；不就绪时给出可读原因</summary>
        public static bool IsAvailable(out string reason)
        {
            reason = "";
            if (!Directory.Exists(EngineDir))
            {
                reason = "未找到分离引擎目录：\n" + EngineDir +
                         "\n\n请把伴奏分离引擎（separator.exe + models\\ 模型文件）放到该目录。";
                return false;
            }
            if (!File.Exists(PackedExe) && !(File.Exists(DevPython) && File.Exists(DevScript)))
            {
                reason = "分离引擎缺少可执行文件：\n" + PackedExe;
                return false;
            }
            if (!Directory.Exists(ModelDir))
            {
                reason = "分离引擎缺少模型目录：\n" + ModelDir;
                return false;
            }
            return true;
        }

        /// <summary>扫描模型目录，返回可分离模型列表（中文字体式的友好名来自 models.txt）</summary>
        public static List<SepModelInfo> GetModels()
        {
            var list = new List<SepModelInfo>();
            if (!Directory.Exists(ModelDir)) return list;
            Dictionary<string, string> names = LoadFriendlyNames();
            string[] files = Directory.GetFiles(ModelDir, "*.onnx");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++)
            {
                string fn = Path.GetFileName(files[i]);
                string display;
                if (!names.TryGetValue(fn, out display)) display = Path.GetFileNameWithoutExtension(fn);
                list.Add(new SepModelInfo { FileName = fn, Display = display, Swapped = IsSwappedModel(fn) });
            }
            return list;
        }

        // 已知「人声/伴奏输出顺序相反」的模型（用户实测：KARA_1 反，KARA_2 与 Inst_HQ_3 正常）
        private static readonly string[] SwappedModels = { "UVR_MDXNET_KARA.onnx" };

        /// <summary>该模型输出的人声/伴奏是否相反。models.txt 里显示名后加 |swap 也能标记。</summary>
        public static bool IsSwappedModel(string modelFile)
        {
            if (string.IsNullOrEmpty(modelFile)) return false;
            string fn = Path.GetFileName(modelFile);
            for (int i = 0; i < SwappedModels.Length; i++)
                if (string.Equals(fn, SwappedModels[i], StringComparison.OrdinalIgnoreCase)) return true;

            string p = Path.Combine(ModelDir, "models.txt");
            if (!File.Exists(p)) return false;
            try
            {
                string[] lines = File.ReadAllLines(p, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    if (!string.Equals(line.Substring(0, eq).Trim(), fn, StringComparison.OrdinalIgnoreCase)) continue;
                    return line.IndexOf("|swap", StringComparison.OrdinalIgnoreCase) > 0;
                }
            }
            catch { }
            return false;
        }

        /// <summary>把两个输出文件的内容对调（文件名保持不变），用于「模型输出顺序相反」的纠正</summary>
        public static bool SwapOutputs(string instrumental, string vocals, out string error)
        {
            error = "";
            try
            {
                if (!File.Exists(instrumental) || !File.Exists(vocals)) { error = "输出文件不存在，无法对调"; return false; }
                string tmp = instrumental + ".swp";
                if (File.Exists(tmp)) File.Delete(tmp);
                File.Move(instrumental, tmp);
                File.Move(vocals, instrumental);
                File.Move(tmp, vocals);
                return true;
            }
            catch (Exception ex) { error = ex.Message; return false; }
        }

        /// <summary>models.txt：每行 文件名=显示名（UTF-8）</summary>
        private static Dictionary<string, string> LoadFriendlyNames()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string p = Path.Combine(ModelDir, "models.txt");
            if (!File.Exists(p)) return map;
            try
            {
                string[] lines = File.ReadAllLines(p, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    int bar = v.IndexOf('|');            // 显示名|swap
                    if (bar > 0) v = v.Substring(0, bar).Trim();
                    if (k.Length > 0 && v.Length > 0) map[k] = v;
                }
            }
            catch { }
            return map;
        }

        public static string[] VideoExts = { ".mp4", ".mkv", ".avi", ".mov", ".flv", ".wmv", ".ts", ".webm", ".m4v", ".mpg", ".mpeg" };
        public static string[] AudioExts = { ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".wma", ".ape" };

        public static bool IsVideo(string path)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            for (int i = 0; i < VideoExts.Length; i++) if (VideoExts[i] == ext) return true;
            return false;
        }

        public static bool IsAudio(string path)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            for (int i = 0; i < AudioExts.Length; i++) if (AudioExts[i] == ext) return true;
            return false;
        }
    }

    /// <summary>一次分离任务的结果</summary>
    public class SepJobResult
    {
        public bool Ok;
        public bool Canceled;
        public string Instrumental = "";
        public string Vocals = "";
        public string Error = "";
        public double Seconds;
    }

    /// <summary>
    /// 跑一次伴奏分离：起引擎进程、解析 PROGRESS / RESULT 行。
    /// Run() 是阻塞的，必须在后台线程调用。
    /// </summary>
    public class SepJob
    {
        private readonly string _input;
        private readonly string _model;
        private readonly string _outDir;
        private readonly bool _denoise;
        private Process _proc;
        private volatile bool _cancel;

        public event Action<int, int> Progress;   // (已完成块, 总块)
        public event Action<string> Log;          // 引擎日志

        public SepJob(string input, string model, string outDir, bool denoise)
        {
            _input = input; _model = model; _outDir = outDir; _denoise = denoise;
        }

        public void Cancel()
        {
            _cancel = true;
            try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { }
        }

        public SepJobResult Run()
        {
            var res = new SepJobResult();
            var sw = Stopwatch.StartNew();
            try
            {
                ProcessStartInfo psi;
                if (SeparatorEngine.IsDevMode)
                {
                    psi = new ProcessStartInfo(Path.Combine(SeparatorEngine.EngineDir, "python.exe"));
                    psi.Arguments = Quote(Path.Combine(SeparatorEngine.EngineDir, "sep_engine.py"));
                }
                else
                {
                    psi = new ProcessStartInfo(Path.Combine(SeparatorEngine.EngineDir, "separator.exe"));
                    psi.Arguments = "";
                }
                psi.Arguments += " --input " + Quote(_input)
                               + " --model-dir " + Quote(SeparatorEngine.ModelDir)
                               + " --model " + Quote(_model)
                               + " --outdir " + Quote(_outDir)
                               + " --format wav"
                               + (_denoise ? " --denoise" : "");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.WorkingDirectory = SeparatorEngine.EngineDir;
                // 引擎内部要调 ffmpeg 解码/编码：把程序目录加进 PATH（便携版自带 ffmpeg.exe）
                psi.EnvironmentVariables["PATH"] = AppPaths.BaseDir + ";" + Environment.GetEnvironmentVariable("PATH");
                // 引擎是 Python 打包的：不固定成 UTF-8 时，中文文件名经管道会变成乱码（.NET 按 UTF-8 读）
                psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                psi.EnvironmentVariables["PYTHONUTF8"] = "1";

                _proc = Process.Start(psi);
                ChildProc.Add(_proc);       // 登记后队列「强行停止」能直接结束分离进程

                string errBuf = "";
                _proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) errBuf += e.Data + "\n";
                };
                _proc.BeginErrorReadLine();

                string line;
                while ((line = _proc.StandardOutput.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("PROGRESS "))
                    {
                        string[] p = line.Split(' ');
                        int done, total;
                        if (p.Length >= 3 && int.TryParse(p[1], out done) && int.TryParse(p[2], out total) && total > 0)
                        {
                            var h = Progress;
                            if (h != null) { try { h(done, total); } catch { } }
                        }
                    }
                    else if (line.StartsWith("RESULT "))
                    {
                        string body = line.Substring(7);
                        string[] kv = body.Split('|');
                        for (int i = 0; i < kv.Length; i++)
                        {
                            int eq = kv[i].IndexOf('=');
                            if (eq <= 0) continue;
                            string k = kv[i].Substring(0, eq).Trim();
                            string v = kv[i].Substring(eq + 1).Trim();
                            if (k == "instrumental") res.Instrumental = v;
                            else if (k == "vocals") res.Vocals = v;
                        }
                    }
                    else
                    {
                        var h = Log;
                        if (h != null) { try { h(line); } catch { } }
                    }
                }
                _proc.WaitForExit();
                int code = _proc.ExitCode;
                ChildProc.Remove(_proc);
                res.Seconds = sw.Elapsed.TotalSeconds;

                // 引擎回传的路径万一读成乱码（中文文件名 + 控制台编码），按输出目录里的实际文件兜底
                if (code == 0)
                {
                    res.Instrumental = ResolveOutput(res.Instrumental, "_Instrumental.wav");
                    res.Vocals = ResolveOutput(res.Vocals, "_Vocals.wav");
                }

                if (_cancel) res.Canceled = true;
                else if (code != 0) res.Error = string.IsNullOrEmpty(errBuf.Trim()) ? ("引擎退出码 " + code) : errBuf.Trim();
                else if (string.IsNullOrEmpty(res.Instrumental) && string.IsNullOrEmpty(res.Vocals))
                    res.Error = "引擎没有输出分离结果。\n" + errBuf.Trim();
                else
                {
                    res.Ok = true;
                    // 个别模型（如 KARA_1）输出的两轨顺序与常规相反：按内容对调文件名，
                    // 这样后面不论播放、试听还是一键制作取「伴奏」，都拿到真正的伴奏。
                    if (SeparatorEngine.IsSwappedModel(_model) && !string.IsNullOrEmpty(res.Instrumental) && !string.IsNullOrEmpty(res.Vocals))
                    {
                        string swErr;
                        if (SeparatorEngine.SwapOutputs(res.Instrumental, res.Vocals, out swErr))
                        {
                            var hl = Log; if (hl != null) { try { hl("该模型（" + Path.GetFileName(_model) + "）输出顺序相反，已自动对调伴奏/人声文件"); } catch { } }
                        }
                        else
                        {
                            var hl = Log; if (hl != null) { try { hl("警告：自动对调失败（" + swErr + "），本次伴奏可能就是人声"); } catch { } }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                res.Seconds = sw.Elapsed.TotalSeconds;
                if (_cancel) res.Canceled = true;
                else res.Error = ex.Message;
            }
            return res;
        }

        /// <summary>
        /// 把引擎回传的路径落到磁盘上的真实文件：回传为空或读成乱码时，
        /// 按「输出目录 + 源文件名 + 后缀」以及目录里的实际文件名兜底。
        /// </summary>
        private string ResolveOutput(string reported, string suffix)
        {
            if (!string.IsNullOrEmpty(reported) && File.Exists(reported)) return reported;
            try
            {
                string candidate = Path.Combine(_outDir, Path.GetFileNameWithoutExtension(_input) + suffix);
                if (File.Exists(candidate)) return candidate;
                string[] files = Directory.GetFiles(_outDir, "*" + suffix);
                if (files.Length > 0)
                {
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    return files[0];
                }
            }
            catch { }
            return "";
        }

        private static string Quote(string s) { return "\"" + s + "\""; }
    }
}