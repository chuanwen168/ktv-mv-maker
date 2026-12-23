using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Windows.Threading;

namespace KTV_MV_maker
{
    /// <summary>队列任务类型。三类队列互斥：同一时刻只允许一类在跑</summary>
    public enum TaskKind
    {
        /// <summary>只烧双排歌词（字幕队列）</summary>
        Subtitle = 0,
        /// <summary>一键制作：分离伴奏 → 伴奏转 AAC → 烧双排歌词 → 双音轨</summary>
        OneClick = 1,
        /// <summary>伴奏分离：分离伴奏 → 伴奏转 AAC → 与源视频合成双音轨</summary>
        Separation = 2
    }

    /// <summary>任务队列里的一条任务：视频 + 歌词（含当前编辑结果）+ 输出 + 参数快照</summary>
    public class MvTask : INotifyPropertyChanged
    {
        public int Id;
        public string VideoPath;
        public string LyricPath;
        public string OutPath;
        /// <summary>加入队列时点上的参数快照（偏移、字号、颜色、水印、分辨率…都在这里面）</summary>
        public ExportOptions Options;
        /// <summary>加入队列时的歌词对象（保留“编辑歌词”里删行/改标题的结果）；伴奏分离任务为 null</summary>
        public KrcLyrics Lyrics;
        /// <summary>被某个工作线程领走（用普通字段，避免后台线程改属性触发绑定异常）</summary>
        public bool Claimed;

        /// <summary>任务类型：字幕 / 一键制作 / 伴奏分离</summary>
        public TaskKind Kind;
        /// <summary>分离模型文件名（一键制作、伴奏分离用）</summary>
        public string SepModel = "";
        /// <summary>伴奏音轨的 AAC 码率（kbps）</summary>
        public int AacBitrate = 128;
        public bool SepDenoise;                 // 分离前是否去噪
        public bool UseVocalsAsInst;            // 音轨2 改用模型的人声文件（伴奏/人声写反时）
        /// <summary>伴奏分离任务：是否合成双音轨视频（false = 只分离出伴奏/人声 wav）</summary>
        public bool SepMux;
        /// <summary>伴奏分离任务：是否单独把伴奏转成 AAC（false = 封装时直接编码伴奏音轨）</summary>
        public bool SepAac;

        /// <summary>任务类型文字（列表里显示）</summary>
        public string KindText
        {
            get
            {
                if (Kind == TaskKind.OneClick) return "一键制作·双音轨";
                if (Kind == TaskKind.Separation) return SepMux ? "伴奏分离·双音轨" : "伴奏分离";
                return "双排字幕";
            }
        }

        private string _status = "等待中";
        private int _progress;
        private string _message = "";

        public string VideoName { get { return Path.GetFileName(VideoPath); } }
        public string OutName { get { return Path.GetFileName(OutPath); } }
        public string OutDir { get { return Path.GetDirectoryName(OutPath); } }

        public string Status
        {
            get { return _status; }
            set { if (_status != value) { _status = value; Raise("Status"); } }
        }

        public int Progress
        {
            get { return _progress; }
            set { if (_progress != value) { _progress = value; Raise("Progress"); } }
        }

        public string Message
        {
            get { return _message; }
            set { if (_message != value) { _message = value ?? ""; Raise("Message"); } }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void Raise(string name)
        {
            var h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>
    /// 全局任务队列（进程内单例）：主界面 / 伴奏分离窗口「加入队列」往里塞任务，
    /// 队列窗口点「开始执行」后按 1–3 个并发在后台跑，主界面继续用来编辑下一首。
    /// 三类队列（字幕 / 一键制作 / 伴奏分离）共用这一套执行器，但同一时刻只允许一类在跑。
    /// </summary>
    public static class TaskQueueService
    {
        public static readonly ObservableCollection<MvTask> Tasks = new ObservableCollection<MvTask>();

        private static bool _running;
        private static volatile bool _stopRequested;
        private static int _seq;
        private static int _workers;
        private static string _ffmpegPath = AppPaths.Combine("ffmpeg.exe");
        private static readonly object _gate = new object();
        private static Dispatcher _ui;
        private static int _concurrency = 2;
        /// <summary>当前在跑的是哪一类队列（只有 _running 为 true 时有意义）</summary>
        private static TaskKind _runningKind = TaskKind.Subtitle;

        /// <summary>队列内容或运行状态变化（主界面刷新“任务队列 N”、窗口刷新按钮）</summary>
        public static event EventHandler Changed;

        public static bool IsRunning { get { return _running; } }
        public static int Concurrency { get { return _concurrency; } }

        /// <summary>正在跑的是哪一类队列</summary>
        public static TaskKind RunningKind { get { return _runningKind; } }

        /// <summary>本类队列是否在跑</summary>
        public static bool IsRunningFor(TaskKind kind) { return _running && _runningKind == kind; }

        /// <summary>是否被另一类队列占着（其它队列工作中）</summary>
        public static bool IsBlockedByOther(TaskKind kind) { return _running && _runningKind != kind; }

        /// <summary>队列名字：字幕队列 / 一键制作队列 / 伴奏分离队列</summary>
        public static string KindName(TaskKind kind)
        {
            if (kind == TaskKind.OneClick) return "一键制作队列";
            if (kind == TaskKind.Separation) return "伴奏分离队列";
            return "字幕队列";
        }

        private static Dispatcher Ui
        {
            get
            {
                if (_ui == null) _ui = System.Windows.Application.Current == null
                    ? Dispatcher.CurrentDispatcher : System.Windows.Application.Current.Dispatcher;
                return _ui;
            }
        }

        private static void UiPost(Action a)
        {
            var d = Ui;
            if (d.CheckAccess()) a();
            else d.BeginInvoke(a);
        }

        public static void RaiseChanged()
        {
            UiPost(delegate
            {
                var h = Changed;
                if (h != null) h(null, EventArgs.Empty);
            });
        }

        /// <summary>深拷贝歌词，避免主界面后续「编辑歌词」把已排队的任务一起改掉</summary>
        private static KrcLyrics CloneLyrics(KrcLyrics src)
        {
            if (src == null) return new KrcLyrics();
            KrcLyrics d = new KrcLyrics();
            d.SongName = src.SongName;
            d.Artist = src.Artist;
            d.GlobalOffset = src.GlobalOffset;
            d.DisplayTitle = src.DisplayTitle;
            for (int i = 0; i < src.Lines.Count; i++)
            {
                LyricLine l = src.Lines[i];
                LyricLine nl = new LyricLine(l.Start, l.Duration);
                nl.IsMeta = l.IsMeta;
                nl.AnnotationChars = l.AnnotationChars;
                for (int j = 0; j < l.Words.Count; j++)
                {
                    LyricWord w = l.Words[j];
                    nl.Words.Add(new LyricWord(w.Start, w.Duration, w.Text));
                }
                d.Lines.Add(nl);
            }
            return d;
        }

        /// <summary>加一条「只烧双排歌词」的任务</summary>
        public static MvTask Add(string video, string lyricPath, string outPath, ExportOptions options, KrcLyrics lyrics)
        {
            return Add(video, lyricPath, outPath, options, lyrics, TaskKind.Subtitle, "", 128, false, false, false, false);
        }

        /// <summary>加一条伴奏分离任务（分离伴奏；可选合成双音轨 + 可选转 AAC）</summary>
        public static MvTask AddSeparation(string video, string outPath, string sepModel, int aacBitrate,
                                           bool sepDenoise, bool useVocalsAsInst, bool muxVideo, bool convertAac)
        {
            return Add(video, "", outPath, null, null, TaskKind.Separation, sepModel, aacBitrate,
                       sepDenoise, useVocalsAsInst, muxVideo, convertAac);
        }

        /// <summary>加一条任务：kind 决定走哪条流水线</summary>
        public static MvTask Add(string video, string lyricPath, string outPath, ExportOptions options, KrcLyrics lyrics,
                                 TaskKind kind, string sepModel, int aacBitrate, bool sepDenoise, bool useVocalsAsInst,
                                 bool muxVideo, bool convertAac)
        {
            MvTask t = new MvTask();
            t.Id = ++_seq;
            t.VideoPath = video;
            t.LyricPath = lyricPath;
            t.OutPath = outPath;
            t.Options = options;
            t.Lyrics = CloneLyrics(lyrics);
            t.Kind = kind;
            t.SepModel = sepModel ?? "";
            t.AacBitrate = aacBitrate <= 0 ? 128 : aacBitrate;
            t.SepDenoise = sepDenoise;
            t.UseVocalsAsInst = useVocalsAsInst;
            t.SepMux = muxVideo;
            t.SepAac = convertAac;
            t.Status = "等待中";
            lock (_gate) { Tasks.Add(t); }
            RaiseChanged();
            return t;
        }

        public static void Remove(MvTask t)
        {
            if (_running) return;
            lock (_gate) { Tasks.Remove(t); }
            RaiseChanged();
        }

        public static void Clear()
        {
            if (_running) return;
            lock (_gate) { Tasks.Clear(); }
            RaiseChanged();
        }

        /// <summary>重置失败/已取消的任务为“等待中”，方便重跑</summary>
        public static void RetryFailed()
        {
            if (_running) return;
            lock (_gate)
            {
                for (int i = 0; i < Tasks.Count; i++)
                {
                    MvTask t = Tasks[i];
                    if (t.Status == "失败" || t.Status == "已取消" || t.Status == "已停止")
                    {
                        t.Status = "等待中";
                        t.Progress = 0;
                        t.Message = "";
                        t.Claimed = false;
                    }
                }
            }
            RaiseChanged();
        }

        public static void Start(string ffmpegPath, int concurrency, TaskKind kind)
        {
            if (_running) return;
            _ffmpegPath = ffmpegPath;
            // 并行 1–3 条；三类队列互斥，同一时刻只允许一类在跑，
            // 避免「分离 + 多路编码」叠在一起把 CPU 打满。
            if (concurrency < 1) concurrency = 1;
            if (concurrency > 3) concurrency = 3;
            _concurrency = concurrency;
            _runningKind = kind;
            _stopRequested = false;
            _workers = _concurrency;
            _running = true;

            for (int i = 0; i < _concurrency; i++)
            {
                Thread th = new Thread(delegate() { WorkerLoop(); });
                th.IsBackground = true;
                th.Name = "MvQueueWorker";
                th.Start();
            }
            RaiseChanged();
        }

        public static void Stop()
        {
            if (!_running) return;
            _stopRequested = true;
            lock (_gate)
            {
                for (int i = 0; i < Tasks.Count; i++)
                {
                    MvTask t = Tasks[i];
                    if (t.Status == "等待中") t.Status = "已取消";
                }
            }
            RaiseChanged();
        }

        /// <summary>
        /// 强行停止：立即结束正在跑的 ffmpeg / 分离进程，不等它自己做完。
        /// 正在跑的任务标成「已停止」并删掉半成品输出文件，排队中的标成「已取消」。
        /// </summary>
        public static void ForceStop()
        {
            if (!_running) return;
            _stopRequested = true;
            try { ChildProc.KillAll(); } catch { }

            var toDelete = new List<string>();
            lock (_gate)
            {
                for (int i = 0; i < Tasks.Count; i++)
                {
                    MvTask t = Tasks[i];
                    if (t.Status == "转换中")
                    {
                        t.Claimed = false;
                        t.Status = "已停止";
                        t.Message = "已强行停止";
                        if (!string.IsNullOrEmpty(t.OutPath)) toDelete.Add(t.OutPath);
                    }
                    else if (t.Status == "等待中")
                    {
                        t.Status = "已取消";
                    }
                }
            }
            RaiseChanged();

            // 半成品输出删掉（ffmpeg 刚退出时文件可能还被锁，重试几次；放后台做，不卡界面）
            Thread th = new Thread(delegate()
            {
                for (int i = 0; i < toDelete.Count; i++)
                {
                    for (int k = 0; k < 10; k++)
                    {
                        try
                        {
                            if (File.Exists(toDelete[i])) File.Delete(toDelete[i]);
                            break;
                        }
                        catch { Thread.Sleep(200); }
                    }
                }
            });
            th.IsBackground = true;
            th.Start();
        }

        private static void WorkerLoop()
        {
            try
            {
                while (true)
                {
                    if (_stopRequested) break;
                    MvTask t = null;
                    lock (_gate)
                    {
                        for (int i = 0; i < Tasks.Count; i++)
                        {
                            // 只领本类任务：三类队列互不抢活
                            if (Tasks[i].Status == "等待中" && !Tasks[i].Claimed && Tasks[i].Kind == _runningKind)
                            {
                                t = Tasks[i];
                                t.Claimed = true;
                                break;
                            }
                        }
                    }
                    if (t == null) break;
                    RunOne(t);
                }
            }
            finally
            {
                int left = Interlocked.Decrement(ref _workers);
                if (left <= 0)
                {
                    // 收尾：如果刚好有本类任务在这瞬间入队，重新拉起一个工作线程把它领走，
                    // 否则任务会卡在「等待中」而队列已经停了。
                    if (!_stopRequested && HasPendingForRunningKind())
                    {
                        Interlocked.Increment(ref _workers);
                        Thread again = new Thread(delegate() { WorkerLoop(); });
                        again.IsBackground = true;
                        again.Name = "MvQueueWorker";
                        again.Start();
                    }
                    else
                    {
                        _running = false;
                        _stopRequested = false;
                        RaiseChanged();
                    }
                }
            }
        }

        /// <summary>是否还有本类队列里「等待中且未被领取」的任务</summary>
        private static bool HasPendingForRunningKind()
        {
            lock (_gate)
            {
                for (int i = 0; i < Tasks.Count; i++)
                {
                    MvTask t = Tasks[i];
                    if (t.Status == "等待中" && !t.Claimed && t.Kind == _runningKind) return true;
                }
            }
            return false;
        }

        private static void SetState(MvTask t, string status, int progress, string message)
        {
            UiPost(delegate
            {
                // 已经被「强行停止」标掉的任务，不要再被后台残留的进度回调改回「失败」
                if (t.Status == "已停止") return;
                if (status != null) t.Status = status;
                if (progress >= 0) t.Progress = progress;
                if (message != null) t.Message = message;
            });
        }

        private static void RunOne(MvTask t)
        {
            string first = t.Kind == TaskKind.Subtitle ? "" : "分离伴奏…";
            SetState(t, "转换中", 0, first);
            string jobTmp = Path.Combine(AppPaths.Combine("mv_tmp"), "queue_" + t.Id);
            try
            {
                if (!File.Exists(t.VideoPath)) { SetState(t, "失败", 0, "视频文件不存在"); return; }
                if (t.Kind != TaskKind.Separation && (t.Lyrics == null || t.Lyrics.Lines.Count == 0))
                { SetState(t, "失败", 0, "歌词为空"); return; }

                // ---- 伴奏分离：分离伴奏 →（可选）伴奏转 AAC →（可选）合成双音轨 ----
                if (t.Kind == TaskKind.Separation)
                {
                    string sepErr;
                    bool okSep = SepPipeline.Run(_ffmpegPath, t.VideoPath, t.OutPath, t.SepModel, t.AacBitrate,
                        t.SepDenoise, t.UseVocalsAsInst, t.SepMux, t.SepAac, jobTmp,
                        delegate(int percent, string text) { SetState(t, null, percent, text); }, out sepErr);
                    if (okSep)
                        SetState(t, "已完成", 100, t.SepMux ? "双音轨：1 原唱 / 2 伴奏" : "伴奏 / 人声已分离（未合成视频）");
                    else
                        SetState(t, "失败", -1, string.IsNullOrEmpty(sepErr) ? "伴奏分离失败（未返回原因）" : sepErr);
                    try { if (Directory.Exists(jobTmp)) Directory.Delete(jobTmp, true); } catch { }
                    return;
                }

                // ---- 一键制作：分离伴奏 → 转 AAC → 烧双排歌词 → 双音轨封装 ----
                if (t.Kind == TaskKind.OneClick)
                {
                    string err;
                    bool okDual = OneClickPipeline.Run(_ffmpegPath, t.VideoPath, t.LyricPath, t.OutPath,
                        t.SepModel, t.AacBitrate, t.SepDenoise, t.UseVocalsAsInst, t.Options, jobTmp,
                        delegate(int percent, string text) { SetState(t, null, percent, text); }, out err);
                    if (okDual && File.Exists(t.OutPath))
                        SetState(t, "已完成", 100, "双音轨：1 原唱 / 2 伴奏");
                    else
                        SetState(t, "失败", -1, string.IsNullOrEmpty(err) ? "一键制作失败（未返回原因）" : err);
                    try { if (Directory.Exists(jobTmp)) Directory.Delete(jobTmp, true); } catch { }
                    return;
                }

                try { if (Directory.Exists(jobTmp)) Directory.Delete(jobTmp, true); } catch { }
                Directory.CreateDirectory(jobTmp);

                MvExporter ex = new MvExporter();
                ex.FfmpegPath = _ffmpegPath;
                ex.TempDir = jobTmp;

                ManualResetEvent done = new ManualResetEvent(false);
                bool ok = false;
                string msg = "";

                ex.ProgressChanged = delegate(int percent, string text)
                {
                    SetState(t, null, percent, text);
                };
                ex.Completed = delegate(bool success, string text)
                {
                    ok = success;
                    msg = text;
                    done.Set();
                };

                ex.Export(t.VideoPath, t.Lyrics, t.OutPath, t.Options);
                done.WaitOne();

                if (ok && File.Exists(t.OutPath))
                {
                    string note = ex.LastEncoderNote;
                    SetState(t, "已完成", 100, string.IsNullOrEmpty(note) ? "" : note);
                }
                else
                {
                    SetState(t, "失败", -1, string.IsNullOrEmpty(msg) ? "合成失败（未返回原因）" : msg);
                }

                try { if (Directory.Exists(jobTmp)) Directory.Delete(jobTmp, true); } catch { }
            }
            catch (Exception ex)
            {
                SetState(t, "失败", -1, ex.Message);
            }
        }
    }
}