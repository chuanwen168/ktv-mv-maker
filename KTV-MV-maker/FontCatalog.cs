using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using Microsoft.Win32;

namespace KTV_MV_maker
{
    /// <summary>一个可选字幕字体</summary>
    public class FontEntry
    {
        public string Display;      // 下拉框显示名
        public string FamilyName;   // ASS Style 里用的字体族名（必须是 libass 认的名字）
        public string FilePath;     // ttf/otf 绝对路径（空=本机已装字体，只知道名字）
        /// <summary>true=Windows 已安装字体（内嵌预览和导出都能直接用）；false=fonts 目录里的字体文件</summary>
        public bool IsSystem;
        public override string ToString() { return Display; }
    }

    /// <summary>
    /// 字体来源扫描：fonts\ 目录里的 ttf/otf（程序自带 + 导入的）与 Windows 已安装字体。
    ///
    /// 关键坑（"导入字体后选字体不生效"的根因）：
    /// ASS 的 Fontname 必须写成字体 name 表里 "Windows 平台(platform=3) 的传统族名(nameID=1)"。
    /// 例：阿里普惠体 → "Alibaba PuHuiTi 3.0 55 Regular"。
    /// 写 WPF 报的 "Alibaba PuHuiTi 3.0"（那是 nameID 16 排版族名 / Mac 记录）匹配不上，
    /// libvlc 的 libass 会静默回落到 Arial/微软雅黑，看起来就是"换了字体没反应"。
    ///
    /// 另外：内嵌预览走 libvlc，它的 libass 只用 DirectWrite 能枚举到的系统已装字体，
    /// 放在 fonts 目录里的 ttf 它看不到（导出用 ffmpeg 的 libass 反而能看到 fontsdir）。
    /// 所以这里额外提供"本机已装字体"列表 + "装到本机"。
    /// </summary>
    public static class FontCatalog
    {
        /// <summary>扫描字体目录；dir 为空时用程序目录 fonts\。返回列表第一项为程序自带字体。</summary>
        public static List<FontEntry> Scan(string dir)
        {
            List<FontEntry> list = new List<FontEntry>();
            if (string.IsNullOrEmpty(dir)) dir = AppPaths.Combine("fonts");

            // 1. 程序自带字体（保证下拉框里永远有默认项）
            FontEntry def = MakeEntry(AppPaths.Combine("fonts", MvExporter.FontFileName));
            if (def != null)
            {
                def.Display = def.FamilyName.IndexOf("Alibaba PuHuiTi", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "默认（阿里巴巴普惠体 3.0）"
                    : "默认（" + def.FamilyName + "）";
                list.Add(def);
            }

            // 2. fonts 目录下其它字体
            try
            {
                if (Directory.Exists(dir))
                {
                    List<string> all = new List<string>();
                    all.AddRange(Directory.GetFiles(dir, "*.ttf"));
                    all.AddRange(Directory.GetFiles(dir, "*.otf"));
                    all.Sort(StringComparer.OrdinalIgnoreCase);
                    foreach (string f in all)
                    {
                        FontEntry e = MakeEntry(f);
                        if (e == null) continue;
                        if (def != null && SameFile(e.FilePath, def.FilePath)) continue;
                        e.Display = e.FamilyName + " · " + Path.GetFileName(f);
                        list.Add(e);
                    }
                }
            }
            catch { }
            return list;
        }

        /// <summary>本机已安装字体（读注册表字体项，再按字体文件解析出 libass 能认的族名）</summary>
        public static List<FontEntry> ScanSystem()
        {
            if (_systemCache != null) return _systemCache;

            List<FontEntry> list = new List<FontEntry>();
            HashSet<string> seenName = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string[]> kvs = new List<string[]>();     // [注册名, 字体文件路径]
            CollectFontRegistry(Registry.LocalMachine, kvs);
            CollectFontRegistry(Registry.CurrentUser, kvs);

            foreach (string[] kv in kvs)
            {
                string regName = kv[0];
                string file = kv[1];

                string family = null;
                if (!string.IsNullOrEmpty(file)) family = ReadFontFamilyName(file);   // nameID 1（platform 3）
                // ttc / 解析不了时用 WPF 读第一个 face 的族名，别退回注册名：
                // 注册名常是 "Microsoft YaHei & Microsoft YaHei UI (TrueType)" 这种多 face 拼接，
                // libass 按这个名字一个都匹配不上，会静默回落成默认字体（"换了本地字体没反应"）
                if (string.IsNullOrEmpty(family) && !string.IsNullOrEmpty(file)) family = WpfFamilyName(file);
                if (string.IsNullOrEmpty(family)) family = regName;                   // 最后才退回注册名

                if (string.IsNullOrEmpty(family) || !seenName.Add(family)) continue;

                FontEntry e = new FontEntry();
                e.FamilyName = family;
                e.FilePath = file ?? "";
                e.IsSystem = true;
                e.Display = regName;
                list.Add(e);
            }

            // 注册表读不到（极少见）时退回 WPF 枚举，至少能用
            if (list.Count == 0)
            {
                try
                {
                    foreach (FontFamily ff in Fonts.SystemFontFamilies)
                    {
                        string n = ff.Source;
                        if (string.IsNullOrEmpty(n) || !seenName.Add(n)) continue;
                        FontEntry e = new FontEntry();
                        e.FamilyName = n;
                        e.FilePath = "";
                        e.IsSystem = true;
                        e.Display = n;
                        list.Add(e);
                    }
                }
                catch { }
            }

            // 中文字体排前面（做卡拉OK字幕基本都用中文字体，英文系统字体排在后面免得翻半天）
            list.Sort(delegate(FontEntry a, FontEntry b)
            {
                int ga = IsCjkName(a.Display) ? 0 : 1;
                int gb = IsCjkName(b.Display) ? 0 : 1;
                if (ga != gb) return ga - gb;
                return string.Compare(a.Display, b.Display, StringComparison.CurrentCultureIgnoreCase);
            });
            _systemCache = list;
            return _systemCache;
        }

        /// <summary>把注册表里的「字体名 → 字体文件」收集成对（HKLM/HKCU 各自的 CurrentVersion\Fonts）</summary>
        private static void CollectFontRegistry(RegistryKey root, List<string[]> list)
        {
            try
            {
                using (RegistryKey key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts"))
                {
                    if (key == null) return;
                    string[] names = key.GetValueNames();
                    string winFonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
                    foreach (string valueName in names)
                    {
                        if (string.IsNullOrEmpty(valueName) || valueName.StartsWith("@")) continue;

                        string name = CleanRegistryName(valueName);
                        if (name.Length == 0) continue;

                        string data = null;
                        try { data = key.GetValue(valueName) as string; } catch { }
                        string file = null;
                        if (!string.IsNullOrEmpty(data))
                        {
                            try
                            {
                                file = data;
                                if (!Path.IsPathRooted(file)) file = Path.Combine(winFonts, file);
                                if (!File.Exists(file)) file = null;
                            }
                            catch { file = null; }
                        }
                        list.Add(new string[] { name, file });
                    }
                }
            }
            catch { }
        }

        /// <summary>"楷体 (TrueType)" → "楷体"</summary>
        private static string CleanRegistryName(string valueName)
        {
            string name = valueName.Trim();
            if (name.EndsWith("(TrueType)", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - "(TrueType)".Length).Trim();
            else if (name.EndsWith("(OpenType)", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - "(OpenType)".Length).Trim();
            int p = name.IndexOf(" (", StringComparison.Ordinal);
            if (p > 0) name = name.Substring(0, p).Trim();
            // ttc 的注册名会把多个 face 拼起来（"Microsoft YaHei & Microsoft YaHei UI"），
            // 截到第一个，跟字体内部族名对齐，显示和匹配都正常
            int amp = name.IndexOf(" & ", StringComparison.Ordinal);
            if (amp > 0) name = name.Substring(0, amp).Trim();
            return name;
        }

        private static List<FontEntry> _systemCache;

        /// <summary>名字里有中文（用于排序：中文字体优先）</summary>
        private static bool IsCjkName(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] >= 0x4E00 && s[i] <= 0x9FFF) return true;
            }
            return false;
        }

        /// <summary>系统字体缓存（首次扫描后复用；装了新字体后调 ClearSystemCache 让下次重扫）</summary>
        public static void ClearSystemCache() { _systemCache = null; }

        /// <summary>该族名是否已经装在本机</summary>
        public static bool IsInstalled(string familyName)
        {
            if (string.IsNullOrEmpty(familyName)) return false;
            List<FontEntry> list = ScanSystem();
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i].FamilyName, familyName, StringComparison.OrdinalIgnoreCase)) return true;
            }
            // 注册名与字体内部族名不一致时（如"仿宋_GB2312" vs "FangSong_GB2312"），再比一次注册名
            string regName = RegistryNameOf(familyName);
            return regName != null;
        }

        /// <summary>按字体文件里解析出的族名反查注册名；找不到返回 null</summary>
        public static string RegistryNameOf(string familyName)
        {
            if (string.IsNullOrEmpty(familyName)) return null;
            List<string[]> kvs = new List<string[]>();
            CollectFontRegistry(Registry.LocalMachine, kvs);
            CollectFontRegistry(Registry.CurrentUser, kvs);
            foreach (string[] kv in kvs)
            {
                if (string.Equals(kv[0], familyName, StringComparison.OrdinalIgnoreCase)) return kv[0];
                if (string.IsNullOrEmpty(kv[1])) continue;
                string fam = ReadFontFamilyName(kv[1]);
                if (string.Equals(fam, familyName, StringComparison.OrdinalIgnoreCase)) return kv[0];
            }
            return null;
        }

        /// <summary>读取字体族名；失败返回 null（说明不是可用字体）</summary>
        public static string FamilyNameOf(string path)
        {
            FontEntry e = MakeEntry(path);
            return e == null ? null : e.FamilyName;
        }

        /// <summary>构造字体项：族名取字体文件 name 表里的名字，读不到再用 WPF 的族名</summary>
        public static FontEntry MakeEntry(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

                string name = ReadFontFamilyName(path);
                if (string.IsNullOrEmpty(name)) name = WpfFamilyName(path);
                if (string.IsNullOrEmpty(name)) return null;

                FontEntry e = new FontEntry();
                e.FamilyName = name;
                e.FilePath = path;
                e.Display = name;
                e.IsSystem = false;
                return e;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>WPF 读族名（备用：name 表解析失败时）</summary>
        private static string WpfFamilyName(string path)
        {
            try
            {
                GlyphTypeface gt = new GlyphTypeface(new Uri(path));
                CultureInfo en = CultureInfo.GetCultureInfo("en-us");
                if (gt.FamilyNames.ContainsKey(en) && !string.IsNullOrEmpty(gt.FamilyNames[en]))
                    return gt.FamilyNames[en].Trim();
                foreach (KeyValuePair<CultureInfo, string> kv in gt.FamilyNames)
                {
                    if (!string.IsNullOrEmpty(kv.Value)) return kv.Value.Trim();
                }
                return null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 解析 ttf/otf 的 name 表，取 libass/DirectWrite 能匹配的族名：
        /// 优先 platform=3(Windows) + 英文(0x409) 的 nameID 1，其次 platform=3 其它语言，
        /// 最后才退回 Mac 记录(nameID 1)、排版族名(nameID 16 [+ 17])。
        /// 只读文件头 + 目录 + name 表，不整文件 LoadAllBytes（几百个字体也很快）。
        /// </summary>
        public static string ReadFontFamilyName(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;

                byte[] head = ReadRange(path, 0, 12);
                if (head == null || head.Length < 12) return null;

                long baseOff = 0;                              // 常规 ttf 从 0 开始；ttc 从第一个 face 的偏移开始
                uint tag = ((uint)head[0] << 24) | ((uint)head[1] << 16) | ((uint)head[2] << 8) | head[3];
                if (tag == 0x74746366u)                        // 'ttcf' 字体集合（msyh.ttc / simsun.ttc 等）
                {
                    uint numFonts = (uint)Math.Max(0, (int)U32(head, 8));
                    if (numFonts < 1 || numFonts > 64) return null;
                    byte[] first = ReadRange(path, 12, 4);     // 第一个 face 在文件里的偏移
                    if (first == null || first.Length < 4) return null;
                    baseOff = (long)(uint)Math.Max(0, (int)U32(first, 0));
                    head = ReadRange(path, baseOff, 12);
                    if (head == null || head.Length < 12) return null;
                    tag = ((uint)head[0] << 24) | ((uint)head[1] << 16) | ((uint)head[2] << 8) | head[3];
                }

                int numTables = U16(head, 4);
                if (numTables <= 0 || numTables > 512) return null;

                byte[] dir = ReadRange(path, baseOff + 12, numTables * 16);
                if (dir == null) return null;

                long nameOff = -1;
                int nameLen = 0;
                for (int i = 0; i < numTables; i++)
                {
                    int r = i * 16;
                    if (r + 16 > dir.Length) break;
                    if (dir[r] == (byte)'n' && dir[r + 1] == (byte)'a' && dir[r + 2] == (byte)'m' && dir[r + 3] == (byte)'e')
                    {
                        nameOff = U32(dir, r + 8);
                        nameLen = (int)Math.Min(U32(dir, r + 12), 512 * 1024);   // name 表很小，限个上限
                        break;
                    }
                }
                if (nameOff <= 0 || nameLen < 6) return null;

                byte[] b = ReadRange(path, nameOff, nameLen);
                if (b == null || b.Length < 6) return null;

                int count = U16(b, 2);
                int stringOffset = U16(b, 4);

                string p3en = null, p3any = null, p1en = null, p1any = null;   // nameID 1
                string t16en = null, t16any = null;                            // nameID 16/17
                string t17en = null, t17any = null;

                for (int i = 0; i < count; i++)
                {
                    int r = 6 + i * 12;
                    if (r + 12 > b.Length) break;
                    int platformId = U16(b, r);
                    int languageId = U16(b, r + 4);
                    int nameId = U16(b, r + 6);
                    if (nameId != 1 && nameId != 16 && nameId != 17) continue;
                    int length = U16(b, r + 8);
                    int offset = stringOffset + U16(b, r + 10);
                    if (length <= 0 || length > 1024 || offset < 0 || offset + length > b.Length) continue;

                    string s;
                    if (platformId == 3 || platformId == 0) s = Encoding.BigEndianUnicode.GetString(b, offset, length);
                    else s = Encoding.GetEncoding(936).GetString(b, offset, length);
                    s = s.Trim().Trim('\0').Trim();
                    if (s.Length == 0) continue;

                    bool isEn = (platformId == 3 && languageId == 0x409) || (platformId == 1 && languageId == 0);
                    bool isWin = platformId == 3;

                    if (nameId == 1)
                    {
                        if (isWin && isEn) { if (p3en == null) p3en = s; }
                        else if (isWin) { if (p3any == null) p3any = s; }
                        else if (isEn) { if (p1en == null) p1en = s; }
                        else { if (p1any == null) p1any = s; }
                    }
                    else if (nameId == 16)
                    {
                        if (isWin && isEn) { if (t16en == null) t16en = s; }
                        else if (t16any == null) t16any = s;
                    }
                    else
                    {
                        if (isWin && isEn) { if (t17en == null) t17en = s; }
                        else if (t17any == null) t17any = s;
                    }
                }

                // Windows 平台传统族名优先：这就是 DirectWrite/libass 认的那个名字
                if (p3en != null) return p3en;
                if (p3any != null) return p3any;
                if (p1en != null) return p1en;
                if (p1any != null) return p1any;

                // 没写 nameID 1 的字体，用「排版族名 + 排版子族名」拼
                string f16 = t16en ?? t16any;
                string f17 = t17en ?? t17any;
                if (f16 != null && f17 != null) return (f16 + " " + f17).Trim();
                return f16;
            }
            catch
            {
                return null;
            }
        }

        private static byte[] ReadRange(string path, long offset, int length)
        {
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < offset + length) length = (int)Math.Max(0, fs.Length - offset);
                    if (length <= 0) return null;
                    byte[] buf = new byte[length];
                    fs.Seek(offset, SeekOrigin.Begin);
                    int read = 0;
                    while (read < length)
                    {
                        int n = fs.Read(buf, read, length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read < length) Array.Resize(ref buf, read);
                    return buf;
                }
            }
            catch
            {
                return null;
            }
        }

        private static int U16(byte[] b, int off)
        {
            if (b == null || off + 1 >= b.Length) return 0;
            return (b[off] << 8) | b[off + 1];
        }

        private static int U32(byte[] b, int off)
        {
            if (b == null || off + 3 >= b.Length) return 0;
            return ((int)b[off] << 24) | ((int)b[off + 1] << 16) | ((int)b[off + 2] << 8) | b[off + 3];
        }

        private static bool SameFile(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }
    }

    /// <summary>
    /// 把字体文件装到"当前用户"（复制到 %LOCALAPPDATA%\Microsoft\Windows\Fonts + 写 HKCU 字体项），
    /// 不需要管理员权限。原因：内嵌预览走 libvlc 的 libass，它只用系统已装字体，
    /// 光把 ttf 放进程序目录它在预览里看不到，所以导入后要么装一下，要么直接用本机已装字体。
    /// </summary>
    public static class FontInstaller
    {
        private const uint WM_FONTCHANGE = 0x001D;
        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xffff);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int AddFontResourceEx(string lpszFilename, uint fl, IntPtr pdv);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
            uint flags, uint timeout, out IntPtr result);

        /// <summary>当前用户字体目录</summary>
        public static string UserFontDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Path.Combine("Microsoft", "Windows", "Fonts"));
        }

        /// <summary>安装字体到当前用户；失败返回 false 并给出原因</summary>
        public static bool Install(string fontFile, string familyName, out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrEmpty(fontFile) || !File.Exists(fontFile))
                {
                    error = "字体文件不存在：" + fontFile;
                    return false;
                }
                if (string.IsNullOrEmpty(familyName)) familyName = Path.GetFileNameWithoutExtension(fontFile);

                string dir = UserFontDir();
                Directory.CreateDirectory(dir);
                string dst = Path.Combine(dir, Path.GetFileName(fontFile));
                if (!string.Equals(Path.GetFullPath(fontFile), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                    File.Copy(fontFile, dst, true);

                string ext = Path.GetExtension(dst).ToLowerInvariant();
                string typeName = (ext == ".otf") ? " (OpenType)" : " (TrueType)";
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Fonts"))
                {
                    if (key == null)
                    {
                        error = "无法写入当前用户的字体注册项";
                        return false;
                    }
                    // 当前用户字体：值数据写完整路径（跟 Win10 1809+ "为当前用户安装" 一致）
                    key.SetValue(familyName + typeName, dst, RegistryValueKind.String);
                }

                AddFontResourceEx(dst, 0, IntPtr.Zero);
                IntPtr res;
                SendMessageTimeout(HWND_BROADCAST, WM_FONTCHANGE, IntPtr.Zero, IntPtr.Zero, 0, 1000, out res);
                FontCatalog.ClearSystemCache();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>
    /// 把字体加载到「当前进程」（GDI 私有字体 FR_PRIVATE）：只有本程序看得到，
    /// 不复制到系统字体目录、不写注册表、不需要管理员权限，进程退出即自动失效。
    ///
    /// 用途：内嵌预览走 libvlc 的 libass。实测它的字体后端是 "directwrite (with GDI)"，
    /// 系统字体集合里没有 fonts 目录里的 ttf，但只要私有加载过，libass 的
    /// fontselect 就能直接命中（日志从回落 Arial 变成 (zcool-gdh, 400, 0) -> zcool-gdh）。
    /// 所以 fonts 目录字体不用「装到本机」也能在预览里看到。
    /// </summary>
    public static class FontPrivateLoad
    {
        private const uint FR_PRIVATE = 0x10;

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int AddFontResourceEx(string lpszFilename, uint fl, IntPtr pdv);

        private static readonly object _lock = new object();
        private static readonly HashSet<string> _loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>加载单个字体文件到本进程；已加载过直接返回 true</summary>
        public static bool EnsureLoaded(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string key;
            try { if (!File.Exists(path)) return false; key = Path.GetFullPath(path); }
            catch { return false; }

            lock (_lock)
            {
                if (_loaded.Contains(key)) return true;
                _loaded.Add(key);                       // 先记账，失败也不反复重试
                try
                {
                    return AddFontResourceEx(key, FR_PRIVATE, IntPtr.Zero) > 0;
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>把目录下的 ttf/otf 全部私有加载（fonts\ 目录用一次就够了）</summary>
        public static int EnsureLoadedDir(string dir)
        {
            int ok = 0;
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
                List<string> all = new List<string>();
                all.AddRange(Directory.GetFiles(dir, "*.ttf"));
                all.AddRange(Directory.GetFiles(dir, "*.otf"));
                all.AddRange(Directory.GetFiles(dir, "*.TTF"));
                all.AddRange(Directory.GetFiles(dir, "*.OTF"));
                foreach (string f in all)
                {
                    if (EnsureLoaded(f)) ok++;
                }
            }
            catch { }
            return ok;
        }
    }
}