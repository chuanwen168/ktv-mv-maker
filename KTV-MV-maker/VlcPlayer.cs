using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace KTV_MV_maker
{
    /// <summary>libvlc 原生 API（P/Invoke，仅用到播放/控制/字幕所需子集）</summary>
    internal static class VlcNative
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetDllDirectory(string path);

        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr libvlc_new(int argc, string[] argv);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr libvlc_media_new_path(IntPtr p_instance, IntPtr path);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr libvlc_media_player_new_from_media(IntPtr p_md);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern void libvlc_media_player_set_hwnd(IntPtr p_mi, IntPtr drawable);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern int libvlc_media_player_play(IntPtr p_mi);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern void libvlc_media_player_pause(IntPtr p_mi);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern void libvlc_media_player_set_pause(IntPtr p_mi, int do_pause);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern void libvlc_media_player_stop(IntPtr p_mi);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern long libvlc_media_player_get_time(IntPtr p_mi);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern void libvlc_media_player_set_time(IntPtr p_mi, long time);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern long libvlc_media_player_get_length(IntPtr p_mi);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern int libvlc_media_player_is_playing(IntPtr p_mi);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern int libvlc_media_player_add_slave(IntPtr p_mi, int type, IntPtr uri, int select);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern void libvlc_media_release(IntPtr p_md);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern void libvlc_media_player_release(IntPtr p_mi);
        [DllImport("libvlc", CallingConvention = CallingConvention.Cdecl)]
        public static extern void libvlc_release(IntPtr p_instance);

        /// <summary>UTF-8 字节串 → 非托管内存指针（libvlc 路径/URI 均要求 UTF-8）</summary>
        public static IntPtr Utf8(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s);
            IntPtr p = Marshal.AllocHGlobal(b.Length + 1);
            Marshal.Copy(b, 0, p, b.Length);
            Marshal.WriteByte(p, b.Length, 0);
            return p;
        }
    }

    /// <summary>视频嵌入宿主：WPF 子窗口句柄，供 libvlc 渲染视频画面</summary>
    public class VlcHost : HwndHost
    {
        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            IntPtr h = CreateWindowEx(0, "static", "", WS_CHILD | WS_VISIBLE,
                0, 0, 0, 0, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            return new HandleRef(this, h);
        }
        protected override void DestroyWindowCore(HandleRef hwnd)
        {
            DestroyWindow(hwnd.Handle);
        }
        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            MoveWindow(Handle, 0, 0, (int)Math.Max(1, sizeInfo.NewSize.Width),
                (int)Math.Max(1, sizeInfo.NewSize.Height), true);
        }
        [DllImport("user32.dll")]
        static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
            int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")]
        static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        static extern bool MoveWindow(IntPtr hwnd, int x, int y, int w, int h, bool repaint);
        const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000;
    }

    /// <summary>
    /// libvlc 播放器封装：全格式内嵌播放（自带解码器，不依赖系统）、
    /// 进度读取/跳转、暂停/停止、ASS 卡拉OK字幕加载。
    /// 库文件存放于程序目录 libvlc\ 子目录（libvlc.dll + libvlccore.dll + plugins\，绿色便携）。
    /// </summary>
    public class VlcPlayer : IDisposable
    {
        private IntPtr _inst = IntPtr.Zero;
        private IntPtr _media = IntPtr.Zero;
        private IntPtr _mp = IntPtr.Zero;
        private string _videoPath;
        private string _playKey;

        /// <summary>宿主窗口句柄（由 VlcHost.Handle 提供）</summary>
        public IntPtr HostHandle { get; set; }

        /// <summary>libvlc 库是否就位（程序目录 libvlc\）</summary>
        public static bool IsAvailable()
        {
            return File.Exists(AppPaths.Combine("libvlc", "libvlc.dll"))
                && Directory.Exists(AppPaths.Combine("libvlc", "plugins"));
        }

        /// <summary>初始化 libvlc 实例（首次调用；可重复调用）</summary>
        public bool Initialize()
        {
            if (_inst != IntPtr.Zero) return true;
            if (!IsAvailable()) return false;
            // 先把 fonts\ 目录的字体私有加载进本进程：libvlc 的 libass 只在系统字体里找，
            // 私有加载后不安装也能渲染（必须在 libvlc_new 之前做，renderer 创建时才枚举字体）
            try { FontPrivateLoad.EnsureLoadedDir(AppPaths.Combine("fonts")); } catch { }
            VlcNative.SetDllDirectory(AppPaths.Combine("libvlc"));
            string[] argv = new string[] { "--no-video-title-show", "--quiet" };
            _inst = VlcNative.libvlc_new(2, argv);
            return _inst != IntPtr.Zero;
        }

        /// <summary>
        /// 播放视频（全格式）。assPath 非空时加载 ASS 卡拉OK字幕。
        /// key 为字幕内容的标识：同一个视频 + 同一份字幕时只从头重播，不再重建播放器。
        ///
        /// 需要重建播放器时，全部排进同一条后台串行队列：旧播放器 stop/release 彻底完成后才建新的。
        /// 两个播放器同时存在时，新 vout 抢不到宿主窗口，会自己弹成独立窗口（画面离开预览框），
        /// 所以"先彻底关掉旧的，再开新的"必须严格串行；串行在后台线程做，UI 不卡。
        /// </summary>
        public void Play(string videoPath, string assPath, string key)
        {
            key = key ?? "";
            bool replay;
            IntPtr mp;
            lock (_sync)
            {
                mp = _mp;
                replay = mp != IntPtr.Zero && _videoPath == videoPath && _playKey == key;
            }
            if (replay)
            {
                VlcNative.libvlc_media_player_set_time(mp, 0);
                VlcNative.libvlc_media_player_play(mp);
                return;
            }
            int gen;
            lock (_sync) gen = ++_gen;
            Post(delegate { ReloadCore(videoPath, assPath, key, gen); });
        }

        /// <summary>新播放器真正开始播放后触发（UI 用来刷新状态文字）</summary>
        public event Action Started;

        private readonly object _sync = new object();
        private readonly Queue<Action> _tasks = new Queue<Action>();
        private Thread _worker;
        private bool _workerStarted;
        private int _gen;                       // 请求代号：新请求/停止会让旧请求作废

        /// <summary>把任务放进唯一的串行后台队列（同一时刻只有一个播放器在生命周期里）</summary>
        private void Post(Action task)
        {
            lock (_sync)
            {
                _tasks.Enqueue(task);
                if (!_workerStarted)
                {
                    _workerStarted = true;
                    _worker = new Thread(WorkerLoop);
                    _worker.IsBackground = true;
                    _worker.Name = "VlcPlayerWorker";
                    _worker.Start();
                }
                Monitor.Pulse(_sync);
            }
        }

        private void WorkerLoop()
        {
            while (true)
            {
                Action task;
                lock (_sync)
                {
                    while (_tasks.Count == 0) Monitor.Wait(_sync);
                    task = _tasks.Dequeue();
                }
                try { task(); }
                catch { }
            }
        }

        private static void RunOnUi(Action action)
        {
            Dispatcher d = Application.Current == null ? null : Application.Current.Dispatcher;
            if (d == null || d.CheckAccess()) action();
            else d.BeginInvoke(action);
        }

        /// <summary>在后台队列里重建播放器：先释放旧的（等它完全退出），再建新的并开播</summary>
        private void ReloadCore(string videoPath, string assPath, string key, int gen)
        {
            IntPtr oldMp, oldMedia;
            lock (_sync)
            {
                if (gen != _gen) return;       // 排到之前又点了别的/被停止，这次作废
                oldMp = _mp;
                oldMedia = _media;
                _mp = IntPtr.Zero;
                _media = IntPtr.Zero;
                _videoPath = videoPath;
                _playKey = key;
            }
            ReleasePlayer(oldMp, oldMedia);     // 阻塞等旧 vout 退出（在后台线程，界面不卡）

            IntPtr mp, media;
            if (!CreatePlayer(videoPath, assPath, out mp, out media))
            {
                RunOnUi(delegate { if (Started != null) Started(); });   // 让 UI 别一直显示"正在加载"
                return;
            }

            bool keep;
            lock (_sync)
            {
                keep = gen == _gen;
                if (keep) { _mp = mp; _media = media; }
            }
            if (!keep)                          // 已被更新的请求取代，丢掉刚建好的
            {
                ReleasePlayer(mp, media);
                return;
            }

            VlcNative.libvlc_media_player_play(mp);
            RunOnUi(delegate { if (Started != null) Started(); });
        }

        private static void ReleasePlayer(IntPtr mp, IntPtr media)
        {
            if (mp != IntPtr.Zero)
            {
                try { VlcNative.libvlc_media_player_stop(mp); } catch { }
                try { VlcNative.libvlc_media_player_release(mp); } catch { }
            }
            if (media != IntPtr.Zero)
            {
                try { VlcNative.libvlc_media_release(media); } catch { }
            }
        }

        private bool CreatePlayer(string videoPath, string assPath, out IntPtr mpOut, out IntPtr mediaOut)
        {
            mpOut = IntPtr.Zero;
            mediaOut = IntPtr.Zero;
            if (_inst == IntPtr.Zero) Initialize();
            if (_inst == IntPtr.Zero) return false;

            IntPtr pPath = VlcNative.Utf8(videoPath);
            IntPtr media;
            try
            {
                media = VlcNative.libvlc_media_new_path(_inst, pPath);
            }
            finally
            {
                Marshal.FreeHGlobal(pPath);   // libvlc 已复制路径，托管侧必须释放
            }
            if (media == IntPtr.Zero) return false;

            IntPtr mp = VlcNative.libvlc_media_player_new_from_media(media);
            if (mp == IntPtr.Zero)
            {
                VlcNative.libvlc_media_release(media);
                return false;
            }

            IntPtr host = HostHandle;      // 宿主句柄先取出来，避免用到一半被换掉
            if (host != IntPtr.Zero)
                VlcNative.libvlc_media_player_set_hwnd(mp, host);

            if (!string.IsNullOrEmpty(assPath) && File.Exists(assPath))
            {
                string uri = "file:///" + assPath.Replace('\\', '/');
                IntPtr pUri = VlcNative.Utf8(uri);
                try
                {
                    VlcNative.libvlc_media_player_add_slave(mp, 0 /*subtitle*/, pUri, 1);
                }
                finally
                {
                    Marshal.FreeHGlobal(pUri);
                }
            }

            mediaOut = media;
            mpOut = mp;
            return true;
        }

        public void Pause()
        {
            IntPtr mp = _mp;
            if (mp != IntPtr.Zero) VlcNative.libvlc_media_player_pause(mp);
        }

        /// <summary>
        /// 显式设置暂停状态（true=暂停、false=继续播放）。
        /// Pause() 是"切换"语义（已暂停时再调反而会继续播），需要确定停住时用这个。
        /// </summary>
        public void SetPaused(bool paused)
        {
            IntPtr mp = _mp;
            if (mp != IntPtr.Zero) VlcNative.libvlc_media_player_set_pause(mp, paused ? 1 : 0);
        }

        /// <summary>同步停止（用户点「停止」；会等解码线程退出，播放中调用有极短卡顿）</summary>
        public void Stop()
        {
            IntPtr mp, media;
            lock (_sync)
            {
                _gen++;
                mp = _mp;
                media = _media;
                _mp = IntPtr.Zero;
                _media = IntPtr.Zero;
                _videoPath = null;
                _playKey = null;
            }
            ReleasePlayer(mp, media);
        }

        /// <summary>
        /// 非阻塞停止：把旧播放器丢给串行队列去 stop/release，UI 线程立刻返回，
        /// 并且保证后续的「加载/重载」一定排在这次释放之后，不会两个播放器打架。
        /// </summary>
        public void StopNonBlocking()
        {
            IntPtr mp, media;
            lock (_sync)
            {
                _gen++;
                mp = _mp;
                media = _media;
                _mp = IntPtr.Zero;
                _media = IntPtr.Zero;
                _videoPath = null;
                _playKey = null;
            }
            if (mp == IntPtr.Zero && media == IntPtr.Zero) return;
            Post(delegate { ReleasePlayer(mp, media); });
        }

        public long GetTime()
        {
            IntPtr mp = _mp;
            return mp == IntPtr.Zero ? 0 : VlcNative.libvlc_media_player_get_time(mp);
        }

        public long GetLength()
        {
            IntPtr mp = _mp;
            return mp == IntPtr.Zero ? 0 : VlcNative.libvlc_media_player_get_length(mp);
        }

        public void Seek(long ms)
        {
            IntPtr mp = _mp;
            if (mp != IntPtr.Zero) VlcNative.libvlc_media_player_set_time(mp, ms);
        }

        public bool IsPlaying()
        {
            IntPtr mp = _mp;
            return mp != IntPtr.Zero && VlcNative.libvlc_media_player_is_playing(mp) == 1;
        }

        public void Dispose()
        {
            Stop();
            if (_inst != IntPtr.Zero)
            {
                VlcNative.libvlc_release(_inst);
                _inst = IntPtr.Zero;
            }
        }
    }
}
