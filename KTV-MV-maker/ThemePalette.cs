using System;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace KTV_MV_maker
{
    /// <summary>
    /// 深色 / 浅色主题的唯一色板来源：主窗、批量窗、音频转码窗共用，
    /// 界面里所有颜色都写成 {DynamicResource &lt;key&gt;}，Fill() 换掉整组画刷即可即时变色。
    /// </summary>
    public static class ThemePalette
    {
        // 深色
        private const string DBg = "#0F1114";
        private const string DHeaderBg = "#141719";
        private const string DPanel = "#171A1F";
        private const string DField = "#12151A";
        private const string DBorder = "#242930";
        private const string DFieldBorder = "#2E343C";
        private const string DChip = "#22262D";
        private const string DChipSel = "#33393F";
        private const string DTrack = "#2A3038";
        private const string DText = "#E6E9ED";
        private const string DTextDim = "#98A2AE";
        private const string DTextMuted = "#6E7885";
        private const string DListText = "#CBD2D9";
        private const string DAccent = "#F2B53C";
        private const string DAccentText = "#171A1F";
        private const string DBtnBg = "#22262D";
        private const string DBtnBorder = "#333A42";
        private const string DQueueBg = "#1F3A2C";
        private const string DQueueBorder = "#3F7A5C";
        private const string DQueueText = "#A7E6C3";

        // 浅色
        private const string LBg = "#EDF0F4";
        private const string LHeaderBg = "#FFFFFF";
        private const string LPanel = "#FFFFFF";
        private const string LField = "#F5F7FA";
        private const string LBorder = "#DBE1E9";
        private const string LFieldBorder = "#CAD3DD";
        private const string LChip = "#EFF2F7";
        private const string LChipSel = "#E1E8F0";
        private const string LTrack = "#D8DFE7";
        private const string LText = "#1B2127";
        private const string LTextDim = "#5B6673";
        private const string LTextMuted = "#7F8A97";
        private const string LListText = "#2B323A";
        private const string LAccent = "#D89A17";
        private const string LAccentText = "#FFFFFF";
        private const string LBtnBg = "#FFFFFF";
        private const string LBtnBorder = "#D5DCE5";
        private const string LQueueBg = "#E4F3EA";
        private const string LQueueBorder = "#B3D9C4";
        private const string LQueueText = "#17633F";

        /// <summary>视频预览区固定深底，浅色主题下也不反光</summary>
        private const string PreviewBg = "#0B0D10";

        public static bool IsLight { get; private set; }

        /// <summary>主题偏好文件：%LocalAppData%\KTV-MV-maker\theme.txt（light / dark）</summary>
        public static string PrefPath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KTV-MV-maker");
            try { Directory.CreateDirectory(dir); } catch { }
            return Path.Combine(dir, "theme.txt");
        }

        public static bool LoadPref()
        {
            try
            {
                string p = PrefPath();
                if (!File.Exists(p)) return false;
                return File.ReadAllText(p).Trim().ToLowerInvariant() == "light";
            }
            catch { return false; }
        }

        public static void SavePref(bool light)
        {
            IsLight = light;
            try { File.WriteAllText(PrefPath(), light ? "light" : "dark"); } catch { }
        }

        /// <summary>把整组画刷写进指定窗口的资源字典（同名覆盖，DynamicResource 会即时刷新）</summary>
        public static void Fill(ResourceDictionary res, bool light)
        {
            IsLight = light;
            res["Bg"] = Brush(light ? LBg : DBg);
            res["HeaderBg"] = Brush(light ? LHeaderBg : DHeaderBg);
            res["Panel"] = Brush(light ? LPanel : DPanel);
            res["Field"] = Brush(light ? LField : DField);
            res["Border"] = Brush(light ? LBorder : DBorder);
            res["FieldBorder"] = Brush(light ? LFieldBorder : DFieldBorder);
            res["Chip"] = Brush(light ? LChip : DChip);
            res["ChipSel"] = Brush(light ? LChipSel : DChipSel);
            res["Track"] = Brush(light ? LTrack : DTrack);
            res["Text"] = Brush(light ? LText : DText);
            res["TextDim"] = Brush(light ? LTextDim : DTextDim);
            res["TextMuted"] = Brush(light ? LTextMuted : DTextMuted);
            res["ListText"] = Brush(light ? LListText : DListText);
            res["Accent"] = Brush(light ? LAccent : DAccent);
            res["AccentText"] = Brush(light ? LAccentText : DAccentText);
            res["BtnBg"] = Brush(light ? LBtnBg : DBtnBg);
            res["BtnBorder"] = Brush(light ? LBtnBorder : DBtnBorder);
            res["QueueBg"] = Brush(light ? LQueueBg : DQueueBg);
            res["QueueBorder"] = Brush(light ? LQueueBorder : DQueueBorder);
            res["QueueText"] = Brush(light ? LQueueText : DQueueText);
            res["PreviewBg"] = Brush(PreviewBg);
        }

        private static SolidColorBrush Brush(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
    }
}
