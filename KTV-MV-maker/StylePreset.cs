using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace KTV_MV_maker
{
    /// <summary>
    /// 字幕样式预设：只装「双排歌词样式」相关的参数（字号、未唱/已唱色、字体、特效、
    /// 片头歌名的字体/字号/颜色、片头高低、倒计时、片头信息开关）。
    /// 不含歌词偏移、不含片头「作者」内容、不含水印与输出设置——那些跟单首歌或别的模块走。
    ///
    /// 一个预设 = presets 目录下的一个 .style 文本文件（UTF-8，key=value，一行一项），
    /// 想多套样式就多存几个文件，也可以直接手改文本再重新套用。
    /// </summary>
    public class StylePreset
    {
        /// <summary>
        /// 预设名（文件名去掉扩展名）。
        /// 必须是属性不能是字段：WPF 绑定（下拉的 DisplayMemberPath / SelectionBoxItem）只认属性，
        /// 绑字段会静默失败，下拉里就是一片空白。
        /// </summary>
        public string Name { get; set; }
        /// <summary>正文字体族名（空 = 用程序默认字体）</summary>
        public string FontName = "";
        /// <summary>正文字号（720p 基准，40-140）</summary>
        public int FontSize = 90;
        /// <summary>未唱颜色（0xRRGGBB）</summary>
        public int TextColor = 0xFFFFFF;
        /// <summary>已唱（卡拉OK）颜色</summary>
        public int KaraokeColor = 0xFFB800;
        /// <summary>片头歌名字体族名（空 = 跟随正文字体）</summary>
        public string TitleFontName = "";
        /// <summary>片头歌名字号（40-240）</summary>
        public int TitleFontSize = 95;
        /// <summary>片头歌名颜色</summary>
        public int TitleColor = 0xFF00FF;
        /// <summary>片头整块底边在画面高度的百分比（50-95）</summary>
        public int IntroBottomPercent = 88;
        /// <summary>K 歌特效：0 扫过 / 1 渐变 / 2 跳过</summary>
        public int Effect = 0;
        /// <summary>是否显示片头歌名/词曲/演唱</summary>
        public bool ShowInfo = true;
        /// <summary>是否显示开唱倒计时</summary>
        public bool Countdown = true;
        /// <summary>倒计时图案（1-3 个字符）</summary>
        public string CountdownChar = "★";
        /// <summary>倒计时图案颜色</summary>
        public int CountdownColor = 0x00A8FF;

        /// <summary>预设目录：exe 同目录 presets\</summary>
        public static string PresetDir
        {
            get { return AppPaths.Combine("presets"); }
        }

        public StylePreset Clone()
        {
            return (StylePreset)MemberwiseClone();
        }

        /// <summary>下拉里直接显示预设名（不依赖模板绑定，任何地方显示都是名字）</summary>
        public override string ToString()
        {
            return string.IsNullOrEmpty(Name) ? "（未命名样式）" : Name;
        }

        /// <summary>扫描预设目录，按文件名排序返回（目录不存在就建一个空的）</summary>
        public static List<StylePreset> LoadAll()
        {
            List<StylePreset> list = new List<StylePreset>();
            try
            {
                string dir = PresetDir;
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string[] files = Directory.GetFiles(dir, "*.style");
                Array.Sort(files, StringComparer.CurrentCultureIgnoreCase);
                for (int i = 0; i < files.Length; i++)
                {
                    StylePreset p = Load(files[i]);
                    if (p != null) list.Add(p);
                }
            }
            catch { }
            return list;
        }

        /// <summary>读一个预设文件；读不出来返回 null（坏文件不影响其它预设）</summary>
        public static StylePreset Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                StylePreset p = new StylePreset();
                p.Name = Path.GetFileNameWithoutExtension(path);
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith("//")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = line.Substring(eq + 1).Trim();
                    p.Set(key, val);
                }
                return p;
            }
            catch { return null; }
        }

        private void Set(string key, string val)
        {
            switch (key)
            {
                case "font": FontName = val; break;
                case "fontsize": FontSize = ToInt(val, FontSize); break;
                case "textcolor": TextColor = ToColor(val, TextColor); break;
                case "karaokecolor": KaraokeColor = ToColor(val, KaraokeColor); break;
                case "titlefont": TitleFontName = val; break;
                case "titlefontsize": TitleFontSize = ToInt(val, TitleFontSize); break;
                case "titlecolor": TitleColor = ToColor(val, TitleColor); break;
                case "intropos": IntroBottomPercent = ToInt(val, IntroBottomPercent); break;
                case "effect": Effect = ToInt(val, Effect); break;
                case "showinfo": ShowInfo = ToBool(val, ShowInfo); break;
                case "countdown": Countdown = ToBool(val, Countdown); break;
                case "countdownchar": if (val.Length > 0) CountdownChar = val; break;
                case "countdowncolor": CountdownColor = ToColor(val, CountdownColor); break;
            }
        }

        /// <summary>写回预设文件（同名覆盖）</summary>
        public void Save(string path)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# KTV-MV-maker 字幕样式预设（可直接手改后重新套用）");
            sb.AppendLine("# 颜色写 #RRGGBB；font / titlefont 留空表示用程序默认字体 / 跟随正文字体");
            sb.AppendLine("font=" + FontName);
            sb.AppendLine("fontsize=" + FontSize.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("textcolor=" + ColorText(TextColor));
            sb.AppendLine("karaokecolor=" + ColorText(KaraokeColor));
            sb.AppendLine("titlefont=" + TitleFontName);
            sb.AppendLine("titlefontsize=" + TitleFontSize.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("titlecolor=" + ColorText(TitleColor));
            sb.AppendLine("intropos=" + IntroBottomPercent.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("effect=" + Effect.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("showinfo=" + (ShowInfo ? "1" : "0"));
            sb.AppendLine("countdown=" + (Countdown ? "1" : "0"));
            sb.AppendLine("countdownchar=" + CountdownChar);
            sb.AppendLine("countdowncolor=" + ColorText(CountdownColor));

            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>预设名 → 文件路径（去掉文件名里不能用的字符）</summary>
        public static string PathOf(string name)
        {
            StringBuilder sb = new StringBuilder();
            char[] bad = Path.GetInvalidFileNameChars();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool ok = true;
                for (int k = 0; k < bad.Length; k++) { if (c == bad[k]) { ok = false; break; } }
                sb.Append(ok ? c : '_');
            }
            string safe = sb.ToString().Trim();
            if (safe.Length == 0) safe = "样式";
            return Path.Combine(PresetDir, safe + ".style");
        }

        private static string ColorText(int rgb)
        {
            return "#" + (rgb & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);
        }

        private static int ToInt(string s, int fallback)
        {
            int v;
            return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        private static bool ToBool(string s, bool fallback)
        {
            if (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "是") return true;
            if (s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase) || s == "否") return false;
            return fallback;
        }

        /// <summary>#RRGGBB / RRGGBB / #AARRGGBB 都能读，读不出用默认值</summary>
        private static int ToColor(string s, int fallback)
        {
            if (string.IsNullOrEmpty(s)) return fallback;
            string t = s.Trim();
            if (t.StartsWith("#")) t = t.Substring(1);
            int v;
            if (!int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return fallback;
            if (t.Length == 8) return v & 0xFFFFFF;   // 带 alpha 的只取 RGB
            if (t.Length == 6) return v;
            return fallback;
        }
    }
}
