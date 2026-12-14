using System;
using System.Collections.Generic;
using System.IO;

namespace KTV_MV_maker
{
    /// <summary>
    /// 「选择文件」对话框的记忆目录。
    /// 歌词一般来自酷狗目录、视频来自各处，两个来源分开记，互不影响。
    /// 存在 %LocalAppData%\KTV-MV-maker\lastdirs.txt
    /// </summary>
    public static class LastDir
    {
        public const string Video = "video";
        public const string Lyric = "lyric";
        public const string Font = "font";

        private static Dictionary<string, string> _map;

        private static string FilePath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KTV-MV-maker");
            try { Directory.CreateDirectory(dir); } catch { }
            return Path.Combine(dir, "lastdirs.txt");
        }

        private static void Load()
        {
            if (_map != null) return;
            var m = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string p = FilePath();
                if (File.Exists(p))
                {
                    string[] lines = File.ReadAllLines(p);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i].Trim();
                        if (line.Length == 0) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        m[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                }
            }
            catch { }
            _map = m;
        }

        /// <summary>取出记住的目录（不存在了返回空串）</summary>
        public static string Get(string key)
        {
            Load();
            string v;
            if (!_map.TryGetValue(key, out v)) return "";
            return Directory.Exists(v) ? v : "";
        }

        /// <summary>记住路径所在目录（传文件或目录都行）</summary>
        public static void Remember(string key, string fileOrDir)
        {
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(fileOrDir)) return;
            string dir = Directory.Exists(fileOrDir) ? fileOrDir : Path.GetDirectoryName(fileOrDir);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            Load();
            string old;
            if (_map.TryGetValue(key, out old) && string.Equals(old, dir, StringComparison.OrdinalIgnoreCase)) return;
            _map[key] = dir;
            try
            {
                var sb = new System.Text.StringBuilder();
                foreach (KeyValuePair<string, string> kv in _map) sb.AppendLine(kv.Key + "=" + kv.Value);
                File.WriteAllText(FilePath(), sb.ToString());
            }
            catch { }
        }

        /// <summary>给对话框设置上次目录（没有记录就保持系统默认）</summary>
        public static void Apply(Microsoft.Win32.FileDialog dlg, string key)
        {
            if (dlg == null) return;
            string dir = Get(key);
            if (dir.Length > 0) dlg.InitialDirectory = dir;
        }
    }
}