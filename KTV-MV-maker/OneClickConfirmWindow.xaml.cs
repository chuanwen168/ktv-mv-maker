using System;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace KTV_MV_maker
{
    /// <summary>
    /// 「加入一键制作队列」的确认框：参数（字幕/水印/分辨率…）已经在编辑面板调好，
    /// 这里只让用户选分离模型和伴奏 AAC 码率，确认后由调用方加入队列。
    /// </summary>
    public partial class OneClickConfirmWindow : Window
    {
        public string ModelFile { get; private set; }
        /// <summary>true=音轨2 用模型的人声文件（伴奏/人声写反时用）</summary>
        public bool UseVocalsAsInst { get; private set; }
        public int Bitrate { get; private set; }
        public bool Denoise { get; private set; }

        public OneClickConfirmWindow(string videoPath, string lyricPath, string outPath, ExportOptions options,
                                     string defaultModel, int defaultBitrate)
        {
            InitializeComponent();

            ThemePalette.Fill(Resources, ThemePalette.LoadPref());
            Background = (Brush)Resources["Bg"];
            Foreground = (Brush)Resources["Text"];

            ModelFile = "";
            // 上次用的码率 / 去噪 / 伴奏来源 都记住，下次打开就是上次的样子
            int savedBr = AppPrefs.GetInt(AppPrefs.SepBitrate, 0);
            Bitrate = savedBr > 0 ? savedBr : (defaultBitrate > 0 ? defaultBitrate : 128);

            txtVideo.Text = "视频：" + Path.GetFileName(videoPath);
            txtLyric.Text = "歌词：" + Path.GetFileName(lyricPath);
            txtOut.Text = "输出：" + Path.GetFileName(outPath);

            string p = "字幕：" + options.FontSize + "px";
            p += " · 双排" + (options.ShowNextLine ? "开" : "关");
            p += " · 水印" + (options.WatermarkEnabled ? "开" : "关");
            p += " · 分辨率跟随源视频";
            p += " · 音轨：1 原唱 / 2 伴奏";
            txtSubParams.Text = p;
            chkDenoise.IsChecked = AppPrefs.GetBool(AppPrefs.SepDenoise, false);
            if (cmbStem != null) cmbStem.SelectedIndex = AppPrefs.GetInt(AppPrefs.SepStem, 0);

            // 模型：优先用上次选过的，其次固定推荐 KARA_2
            string prefer = defaultModel;
            if (string.IsNullOrEmpty(prefer)) prefer = AppPrefs.Get(AppPrefs.SepModel, "");
            LoadModels(prefer);
            SelectBitrate(Bitrate);

            string reason;
            if (!SeparatorEngine.IsAvailable(out reason))
            {
                txtModelHint.Text = "分离引擎不可用";
                txtBitrateHint.Text = reason;
            }
        }

        private void LoadModels(string prefer)
        {
            var models = SeparatorEngine.GetModels();
            cmbModel.Items.Clear();
            for (int i = 0; i < models.Count; i++) cmbModel.Items.Add(models[i]);
            if (cmbModel.Items.Count == 0)
            {
                txtModelHint.Text = "未找到模型";
                return;
            }

            int sel = FindModel(models, prefer);
            if (sel < 0) sel = FindModel(models, "UVR_MDXNET_KARA_2.onnx");     // 推荐：KARA_2
            if (sel < 0) sel = FindModelLike(models, "KARA_2");
            if (sel < 0) sel = FindModelLike(models, "KARA");
            cmbModel.SelectedIndex = sel < 0 ? 0 : sel;
            txtModelHint.Text = cmbModel.Items.Count + " 个模型";
        }

        /// <summary>按文件名精确找模型（找不到返回 -1）</summary>
        private static int FindModel(System.Collections.Generic.List<SepModelInfo> models, string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return -1;
            for (int i = 0; i < models.Count; i++)
                if (string.Equals(models[i].FileName, fileName, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>按文件名片段找模型（找不到返回 -1）</summary>
        private static int FindModelLike(System.Collections.Generic.List<SepModelInfo> models, string keyword)
        {
            for (int i = 0; i < models.Count; i++)
                if (models[i].FileName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return i;
            return -1;
        }

        private void SelectBitrate(int kbps)
        {
            for (int i = 0; i < cmbBitrate.Items.Count; i++)
            {
                var item = cmbBitrate.Items[i] as System.Windows.Controls.ComboBoxItem;
                if (item == null || item.Tag == null) continue;
                int v;
                if (int.TryParse(item.Tag.ToString(), out v) && v == kbps) { cmbBitrate.SelectedIndex = i; return; }
            }
            cmbBitrate.SelectedIndex = 2;   // 128
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            var model = cmbModel.SelectedItem as SepModelInfo;
            if (model == null)
            {
                MessageBox.Show(this, "请选择分离模型。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var item = cmbBitrate.SelectedItem as System.Windows.Controls.ComboBoxItem;
            int n = 128;
            if (item != null && item.Tag != null) int.TryParse(item.Tag.ToString(), out n);

            ModelFile = model.FileName;
            Bitrate = n < 32 ? 128 : n;
            Denoise = chkDenoise.IsChecked == true;
            UseVocalsAsInst = cmbStem != null && cmbStem.SelectedIndex == 1;

            // 记住这次的模型 / 码率 / 去噪 / 伴奏来源
            AppPrefs.SetAll(AppPrefs.SepModel, ModelFile,
                            AppPrefs.SepBitrate, Bitrate.ToString(),
                            AppPrefs.SepDenoise, Denoise ? "1" : "0",
                            AppPrefs.SepStem, UseVocalsAsInst ? "1" : "0");

            DialogResult = true;
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}