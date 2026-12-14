using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace KTV_MV_maker
{
    /// <summary>
    /// 正在跑的 ffmpeg / 分离引擎子进程登记表。
    /// 队列「强行停止」时按这张表直接结束进程，不用等它们自己跑完。
    /// </summary>
    public static class ChildProc
    {
        private static readonly List<Process> _list = new List<Process>();

        public static void Add(Process p)
        {
            if (p == null) return;
            lock (_list) { _list.Add(p); }
        }

        public static void Remove(Process p)
        {
            if (p == null) return;
            lock (_list) { _list.Remove(p); }
        }

        /// <summary>结束所有登记中的子进程（已退出/已释放的忽略），并等它们真正退出</summary>
        public static void KillAll()
        {
            Process[] arr;
            lock (_list) { arr = _list.ToArray(); _list.Clear(); }
            for (int i = 0; i < arr.Length; i++)
            {
                try { if (!arr[i].HasExited) arr[i].Kill(); }
                catch { }
            }
            // 等进程真正退出，否则它写着的文件还锁着，半成品删不掉
            for (int i = 0; i < arr.Length; i++)
            {
                try { if (!arr[i].HasExited) arr[i].WaitForExit(1500); } catch { }
            }
        }
    }
}