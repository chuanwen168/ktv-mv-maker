using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace KTV_MV_maker
{
    /// <summary>
    /// 少量「记住上次选择」的偏好项（分离模型、码率、去噪、伴奏来源…）。
    /// 存在 %LocalAppData%\KTV-MV-maker\prefs.txt，一行一个 key=value。
    /// </summary>
    public static class AppPrefs
    {
        public const string SepModel = "sep.model";
        public const string SepBitrate = "sep.bitrate";
        public const string SepDenoise = "sep.denoise";
        public const string SepStem = "sep.stem";
        /// <summary>伴奏分离：是否合成双音轨视频</summary>
        public const string SepMux = "sep.mux";
        /// <summary>伴奏分离：是否单独把伴奏转 AAC</summary>
        public const string SepAac = "sep.aac";
        /// <summary>各队列上次选的并行数（1–3）</summary>
        public const string QueueParSub = "queue.par.sub";
        public const string QueueParOne = "queue.par.one";
        public const string QueueParSep = "queue.par.sep";

        private static Dictionary<string, string> _map;

        private static string FilePath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KTV-MV-maker");
            try { Directory.CreateDirectory(dir); } catch { }
            return Path.Combine(dir, "prefs.txt");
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

        /// <summary>写入一批值并落盘（一次写多条，避免反复读写文件）</summary>
        public static void SetAll(params string[] keyValues)
        {
            Load();
            for (int i = 0; i + 1 < keyValues.Length; i += 2)
            {
                if (string.IsNullOrEmpty(keyValues[i])) continue;
                _map[keyValues[i]] = keyValues[i + 1] ?? "";
            }
            try
            {
                var sb = new System.Text.StringBuilder();
                foreach (KeyValuePair<string, string> kv in _map) sb.AppendLine(kv.Key + "=" + kv.Value);
                File.WriteAllText(FilePath(), sb.ToString());
            }
            catch { }
        }

        public static void Set(string key, string value)
        {
            SetAll(key, value);
        }

        public static string Get(string key, string def)
        {
            Load();
            string v;
            if (!_map.TryGetValue(key, out v) || v.Length == 0) return def;
            return v;
        }

        public static int GetInt(string key, int def)
        {
            string s = Get(key, null);
            int v;
            if (!string.IsNullOrEmpty(s) && int.TryParse(s, out v)) return v;
            return def;
        }

        public static bool GetBool(string key, bool def)
        {
            string s = Get(key, null);
            if (string.IsNullOrEmpty(s)) return def;
            return s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
        }

        public static void SetInt(string key, int value)
        {
            Set(key, value.ToString(CultureInfo.InvariantCulture));
        }

        public static void SetBool(string key, bool value)
        {
            Set(key, value ? "1" : "0");
        }
    }
}