using System;
using System.Collections.Generic;
using System.IO;

namespace KTV_MV_maker
{
    /// <summary>歌词单个字（含逐字时间轴）</summary>
    public class LyricWord
    {
        /// <summary>该字在整首歌中的起始时间（毫秒）</summary>
        public int Start;
        /// <summary>该字持续时长（毫秒）</summary>
        public int Duration;
        /// <summary>字文本</summary>
        public string Text;

        public LyricWord(int start, int duration, string text)
        {
            Start = start;
            Duration = duration;
            Text = text;
        }

        /// <summary>该字结束时间（毫秒）</summary>
        public int End { get { return Start + Duration; } }
    }

    /// <summary>歌词句子（KTV 双排歌词的基本单元）</summary>
    public class LyricLine
    {
        /// <summary>句子起始时间（毫秒）</summary>
        public int Start;
        /// <summary>句子持续时长（毫秒）</summary>
        public int Duration;
        /// <summary>句内逐字（含字级时间轴）</summary>
        public List<LyricWord> Words = new List<LyricWord>();
        /// <summary>是否为歌曲信息行（歌名-歌手、词/曲/编曲/混音等，非正式歌词）</summary>
        public bool IsMeta;
        /// <summary>开头作为演唱者/角色注释的字数（如“男：”“Selina：”），这些字不参与卡拉OK变色，保持默认底色</summary>
        public int AnnotationChars;

        public LyricLine(int start, int duration)
        {
            Start = start;
            Duration = duration;
        }

        /// <summary>整句文本（逐字拼接）</summary>
        public string FullText
        {
            get
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                foreach (LyricWord w in Words) sb.Append(w.Text);
                return sb.ToString();
            }
        }

        /// <summary>句子结束时间（毫秒）</summary>
        public int End { get { return Start + Duration; } }

        /// <summary>定位到指定时间（毫秒）所演唱的字；返回 null 表示尚未唱到或已唱完</summary>
        public LyricWord WordAt(int ms)
        {
            if (Words.Count == 0) return null;
            LyricWord current = null;
            foreach (LyricWord w in Words)
            {
                if (ms >= w.Start) current = w;
                else break;
            }
            return current;
        }
    }

    /// <summary>整首歌词</summary>
    public class KrcLyrics
    {
        /// <summary>歌曲名（ti 标签）</summary>
        public string SongName = "";
        /// <summary>歌手（ar 标签）</summary>
        public string Artist = "";
        /// <summary>全局时间偏移（毫秒，KRC timeline offset / LRC offset 标签）</summary>
        public int GlobalOffset = 0;
        /// <summary>歌词句子列表（按时间升序）</summary>
        public List<LyricLine> Lines = new List<LyricLine>();

        /// <summary>用户自定义的开场标题（为空时用"歌名 - 歌手"）</summary>
        public string DisplayTitle = "";

        /// <summary>开场居中显示的标题：优先用 DisplayTitle，否则回退到"歌名 - 歌手"</summary>
        public string EffectiveTitle
        {
            get
            {
                string custom = (DisplayTitle ?? "").Trim();
                if (custom.Length > 0) return custom;
                string s = (SongName ?? "").Trim();
                string a = (Artist ?? "").Trim();
                if (s.Length > 0 && a.Length > 0) return s + " - " + a;
                return s.Length > 0 ? s : a;
            }
        }

        /// <summary>开场第一行的歌名（自定义标题优先，其次 ti；不再拼接"歌名 - 歌手"）</summary>
        public string InfoTitle
        {
            get
            {
                string custom = (DisplayTitle ?? "").Trim();
                if (custom.Length > 0) return custom;
                return (SongName ?? "").Trim();
            }
        }

        /// <summary>演唱者（ar 标签；缺失时可由视频文件名补齐，显示为"演唱：xxx"）</summary>
        public string InfoArtist
        {
            get { return (Artist ?? "").Trim(); }
        }

        /// <summary>
        /// 歌名/歌手缺失时，用视频文件名补齐（如 "by2-我知道.mp4" → 歌名"我知道"、演唱"by2"）。
        /// 已有的一半信息会用来判断文件名里哪一侧是歌名，兼容"歌手-歌名"与"歌名-歌手"两种顺序。
        /// </summary>
        public void FillMissingInfoFromFileName(string mediaPath)
        {
            string song = (SongName ?? "").Trim();
            string artist = (Artist ?? "").Trim();
            if (song.Length > 0 && artist.Length > 0) return;
            if (string.IsNullOrEmpty(mediaPath)) return;

            string name;
            try { name = Path.GetFileNameWithoutExtension(mediaPath); }
            catch { return; }
            name = CleanMediaName(name);
            if (name.Length == 0) return;

            string left, right;
            if (!SplitArtistTitle(name, out left, out right)) return;

            string newSong = song, newArtist = artist;
            if (song.Length == 0 && artist.Length == 0)
            {
                // 都缺失：纯英文/数字的一侧更像歌手名（by2-我知道），否则按"歌手-歌名"
                if (IsAsciiOnly(left) && !IsAsciiOnly(right)) { newArtist = left; newSong = right; }
                else if (IsAsciiOnly(right) && !IsAsciiOnly(left)) { newArtist = right; newSong = left; }
                else { newArtist = left; newSong = right; }
            }
            else if (song.Length == 0)
            {
                // 已知歌手：文件名里与歌手同名的一侧是歌手，另一侧是歌名
                if (SameName(artist, left)) { newArtist = left; newSong = right; }
                else if (SameName(artist, right)) { newArtist = right; newSong = left; }
                else { newSong = right; }
            }
            else
            {
                // 已知歌名：文件名里与歌名同名的一侧是歌名，另一侧是歌手
                if (SameName(song, left)) { newSong = left; newArtist = right; }
                else if (SameName(song, right)) { newSong = right; newArtist = left; }
                else { newArtist = left; }
            }

            if (song.Length == 0 && newSong.Length > 0) SongName = newSong;
            if (artist.Length == 0 && newArtist.Length > 0) Artist = newArtist;
        }

        /// <summary>去掉文件名尾部纯英文/数字括号（(Official MV)、(1080P) 等），便于拆歌名歌手</summary>
        private static string CleanMediaName(string name)
        {
            name = (name ?? "").Trim();
            while (name.Length > 2)
            {
                char last = name[name.Length - 1];
                char open;
                if (last == ')') open = '(';
                else if (last == '）') open = '（';
                else if (last == ']') open = '[';
                else if (last == '】') open = '【';
                else break;
                int a = name.LastIndexOf(open);
                if (a < 0) break;
                string inner = name.Substring(a + 1, name.Length - a - 2);
                if (!IsAsciiOnly(inner)) break;
                name = name.Substring(0, a).TrimEnd();
            }
            return name.Trim();
        }

        /// <summary>按最后一个破折号拆开（歌名里可能自带 '-'，所以取最后一个）</summary>
        private static bool SplitArtistTitle(string name, out string left, out string right)
        {
            left = "";
            right = "";
            int cut = -1;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (c == '-' || c == '－' || c == '—' || c == '–') cut = i;
            }
            if (cut <= 0 || cut >= name.Length - 1) return false;
            left = name.Substring(0, cut).Trim();
            right = name.Substring(cut + 1).Trim();
            return left.Length > 0 && right.Length > 0;
        }

        /// <summary>两侧名字是否同一个（忽略空白与大小写，允许一方是另一方的前缀）</summary>
        private static bool SameName(string a, string b)
        {
            string ka = NormalizeName(a);
            string kb = NormalizeName(b);
            if (ka.Length == 0 || kb.Length == 0) return false;
            if (ka == kb) return true;
            return ka.StartsWith(kb, StringComparison.Ordinal) || kb.StartsWith(ka, StringComparison.Ordinal);
        }

        private static string NormalizeName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c)) continue;
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>是否只含 ASCII 字符（英文字母/数字/符号），用于判断文件名哪一侧像歌手名</summary>
        private static bool IsAsciiOnly(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s)
            {
                if (c >= 0x80) return false;
            }
            return true;
        }

        /// <summary>定位指定时间（毫秒）正在演唱的句子；返回 null 表示无歌词或尚未开始</summary>
        public LyricLine LineAt(int ms)
        {
            int idx = IndexAt(ms);
            return idx < 0 ? null : Lines[idx];
        }

        /// <summary>定位指定时间（毫秒）正在演唱的句子索引；返回 -1 表示无歌词或尚未开始</summary>
        public int IndexAt(int ms)
        {
            int idx = -1;
            for (int n = 0; n < Lines.Count; n++)
            {
                if (ms >= Lines[n].Start) idx = n;
                else break;
            }
            return idx;
        }

        /// <summary>指定句子之后的下一个句子（用于双排歌词的"下一句"）</summary>
        public LyricLine NextLine(LyricLine line)
        {
            if (line == null || Lines.Count == 0) return null;
            int idx = Lines.IndexOf(line);
            if (idx < 0 || idx + 1 >= Lines.Count) return null;
            return Lines[idx + 1];
        }

        /// <summary>总字数</summary>
        public int WordCount
        {
            get
            {
                int n = 0;
                foreach (LyricLine l in Lines) n += l.Words.Count;
                return n;
            }
        }
    }
}
