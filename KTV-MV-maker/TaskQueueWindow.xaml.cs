using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KTV_MV_maker
{
    public partial class TaskQueueWindow : Window
    {
        private readonly string _ffmpegPath;
        private readonly bool _oneClick;                        // true=一键制作队列视图，false=字幕队列视图
        private readonly System.ComponentModel.ICollectionView _view;

        public TaskQueueWindow(string ffmpegPath, bool oneClick)
        {
            InitializeComponent();
            _ffmpegPath = ffmpegPath;
            _oneClick = oneClick;

            ThemePalette.Fill(Resources, ThemePalette.LoadPref());
            Background = (Brush)Resources["Bg"];
            Foreground = (Brush)Resources["Text"];

            // 两个队列共用同一个后台执行器（串行），只是这里按类型分开显示
            var view = new System.Windows.Data.ListCollectionView(TaskQueueService.Tasks);
            view.Filter = delegate(object o)
            {
                MvTask t = o as MvTask;
                if (t == null) return false;
                return _oneClick ? t.DualAudio : !t.DualAudio;
            };
            _view = view;
            lstTasks.ItemsSource = _view;

            if (_oneClick)
            {
                txtTitle.Text = "一键制作队列";
                txtSubtitle.Text = "分离伴奏 → 伴奏转 AAC → 烧双排歌词 → 双音轨（1 原唱 / 2 伴奏）· 可与字幕队列互斥运行，并行 1–3 条";
                txtEmpty.Text = "还没有一键制作任务：在主界面调好参数后点「加入一键制作队列」，选好伴奏码率就会排到这里。";
            }
            else
            {
                txtTitle.Text = "字幕队列";
                txtSubtitle.Text = "主界面调好字幕参数 → 加入字幕队列 → 这里统一排队合成（只做歌词，不动音轨）· 并行 1–3 条，与一键制作队列互斥";
            }

            TaskQueueService.Changed += ServiceChanged;
            Closed += delegate { TaskQueueService.Changed -= ServiceChanged; };

            RefreshUi();
        }

        private void ServiceChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(delegate { _view.Refresh(); RefreshUi(); }));
        }

        private void RefreshUi()
        {
            int total = 0, waiting = 0, running = 0, done = 0, failed = 0, cancelled = 0;
            for (int i = 0; i < TaskQueueService.Tasks.Count; i++)
            {
                MvTask t = TaskQueueService.Tasks[i];
                if (t.DualAudio != _oneClick) continue;   // 只统计本队列的任务
                total++;
                switch (t.Status)
                {
                    case "等待中": waiting++; break;
                    case "转换中": running++; break;
                    case "已完成": done++; break;
                    case "失败": failed++; break;
                    default: cancelled++; break;
                }
            }

            bool busy = TaskQueueService.IsRunning;
            bool mine = TaskQueueService.IsRunningFor(_oneClick);          // 本队列自己在跑
            bool blocked = TaskQueueService.IsBlockedByOther(_oneClick);   // 被另一类队列占着

            txtEmpty.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
            btnStart.IsEnabled = !busy && waiting > 0;
            btnStop.IsEnabled = busy;
            btnForceStop.IsEnabled = busy;
            btnRemove.IsEnabled = !busy && total > 0;
            btnClear.IsEnabled = !busy && total > 0;
            btnRetry.IsEnabled = !busy && (failed > 0 || cancelled > 0);

            string name = _oneClick ? "一键制作队列" : "字幕队列";
            string s = "共 " + total + " 个任务";
            if (waiting > 0) s += " · 等待 " + waiting;
            if (running > 0) s += " · 进行中 " + running;
            if (done > 0) s += " · 已完成 " + done;
            if (failed > 0) s += " · 失败 " + failed;
            if (cancelled > 0) s += " · 已取消/已停止 " + cancelled;
            if (mine) s += "　（本队列执行中，并行 " + TaskQueueService.Concurrency + " 条，不影响继续编辑）";
            else if (blocked) s += "　（" + (TaskQueueService.RunningDual ? "一键制作队列" : "字幕队列") + "正在运行，本队列需等它结束后才能开始）";
            txtSummary.Text = s;

            btnStart.ToolTip = blocked
                ? ((TaskQueueService.RunningDual ? "一键制作队列" : "字幕队列") + "正在运行：两类队列不能同时跑，等它结束再开始")
                : "从「等待中」的任务开始跑；并行数可选 1–3，跑完一个自动接下一个";

            Title = name + " · " + total + " 个任务" + (busy ? "（运行中）" : "");
        }

        /// <summary>并行数取工具条上的下拉框（1–3 条）</summary>
        private int SelectedConcurrency()
        {
            if (cmbParallel == null || cmbParallel.SelectedIndex < 0) return 2;
            return cmbParallel.SelectedIndex + 1;
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            if (TaskQueueService.IsRunning)
            {
                if (TaskQueueService.IsBlockedByOther(_oneClick))
                    MessageBox.Show(this,
                        (TaskQueueService.RunningDual ? "一键制作队列" : "字幕队列") + "正在运行。\n两类队列不能同时跑（避免 CPU 打满），等它结束后再开始本队列。",
                        "提示");
                return;
            }

            if (!File.Exists(_ffmpegPath))
            {
                MessageBox.Show(this, "未找到 ffmpeg：" + _ffmpegPath, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            int waiting = 0;
            for (int i = 0; i < TaskQueueService.Tasks.Count; i++)
            {
                MvTask t = TaskQueueService.Tasks[i];
                if (t.DualAudio == _oneClick && t.Status == "等待中") waiting++;
            }
            if (waiting == 0)
            {
                MessageBox.Show(this, "本队列没有「等待中」的任务。\n失败的任务可以先点「重试失败」再开始。", "提示");
                return;
            }

            TaskQueueService.Start(_ffmpegPath, SelectedConcurrency(), _oneClick);
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            TaskQueueService.Stop();
        }

        private void BtnForceStop_Click(object sender, RoutedEventArgs e)
        {
            if (!TaskQueueService.IsRunning) return;
            if (MessageBox.Show(this, "强行停止？正在跑的任务会被立即中断，半成品输出会被删掉。\n（已完成的不受影响；被中断的任务可以「重试失败」重跑）",
                                "确认", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
            TaskQueueService.ForceStop();
        }

        private void BtnRemove_Click(object sender, RoutedEventArgs e)
        {
            if (TaskQueueService.IsRunning) return;
            int n = lstTasks.SelectedItems.Count;
            if (n == 0) { MessageBox.Show(this, "先在列表里选中要移除的任务。", "提示"); return; }
            for (int i = lstTasks.SelectedItems.Count - 1; i >= 0; i--)
                TaskQueueService.Remove((MvTask)lstTasks.SelectedItems[i]);
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            if (TaskQueueService.IsRunning) return;
            if (TaskQueueService.Tasks.Count == 0) return;
            if (MessageBox.Show(this, "清空整个任务列表？（不会删除已经合成好的文件）", "确认",
                                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            TaskQueueService.Clear();
        }

        private void BtnRetry_Click(object sender, RoutedEventArgs e)
        {
            TaskQueueService.RetryFailed();
        }

        private void BtnOpenDir_Click(object sender, RoutedEventArgs e)
        {
            string dir = "";
            for (int i = 0; i < TaskQueueService.Tasks.Count; i++)
            {
                string d = TaskQueueService.Tasks[i].OutDir;
                if (!string.IsNullOrEmpty(d) && Directory.Exists(d)) { dir = d; break; }
            }
            if (dir.Length == 0) { MessageBox.Show(this, "还没有输出目录可打开。", "提示"); return; }
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
