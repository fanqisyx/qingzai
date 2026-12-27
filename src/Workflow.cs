using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Qingzai
{
    internal partial class Desktop
    {
        private Job selectedJob, accessJob;
        private string sessionFile;
        private bool accessBlocked;
        private bool useProfile, pendingProfile;

        public void OpenPendingVerification()
        {
            var job = jobs.FirstOrDefault(x => x.NeedsSession);
            if (job != null) ShowAccess(job);
        }

        private bool WorkflowAction(string action)
        {
            switch (action) {
                case "video": ListFormats(false); break;
                case "audio": ListFormats(true); break;
                case "later": case "accessClose": CloseDialog(); break;
                case "download": ConfirmFormat(); break;
                case "access": ShowAccess(jobs.FirstOrDefault(x => x.NeedsSession)); break;
                case "visit":
                    try {
                        VerificationBrowser.Open(accessJob);
                        pendingProfile = true;
                        SessionLabels();
                    } catch (Exception ex) { Text("AccessNotice").Text = ex.Message; }
                    break;
                case "selectFile": SelectSession(); break;
                case "forget":
                    useProfile = false;
                    pendingProfile = true;
                    sessionFile = null;
                    settings.RememberVerification = false;
                    UI<CheckBox>("Remember").IsChecked = false;
                    SessionLabels();
                    Text("AccessNotice").Text = "已断开。专用窗口的登录数据仍保留在本机，如需注销请在窗口内退出账号。";
                    Save();
                    break;
                case "anonymous":
                    useProfile = pendingProfile = settings.RememberVerification = false;
                    sessionFile = null;
                    SessionLabels();
                    goto case "accessRetry";
                case "accessRetry":
                    if (pendingProfile) {
                        if (VerificationBrowser.IsOpen || !VerificationBrowser.HasProfile) {
                            Text("AccessNotice").Text = "请先完成验证并关闭整个专用窗口。";
                            return true;
                        }
                        sessionFile = null;
                        useProfile = true;
                        settings.RememberVerification = UI<CheckBox>("Remember").IsChecked == true;
                    }
                    SessionLabels();
                    Save();
                    var retry = accessJob;
                    CloseDialog();
                    accessBlocked = false;
                    if (retry == null) Schedule();
                    else if (retry.Probing) Reparse(retry);
                    else Restart(retry);
                    break;
                default: return false;
            }
            return true;
        }

        private void CloseDialog()
        {
            UI<Grid>("Picker").Visibility = UI<Grid>("Access").Visibility = Visibility.Collapsed;
            UI<Grid>("Main").IsEnabled = true;
            selectedJob = accessJob = null;
        }
        private bool CanRestart(Job job)
        {
            if (job.Busy || !jobs.Contains(job)) return false;
            if (jobs.Any(x => x != job && x.Id == job.Id && x.Pending)) {
                Note("已有这个视频的任务，请使用队列中的那一项。", true);
                return false;
            }
            return true;
        }
        private void Reparse(Job job)
        {
            if (!CanRestart(job)) return;
            if (accessBlocked && job.NeedsSession) { ShowAccess(job); return; }
            job.Choices = null;
            job.Selected = null;
            job.OpenWhenReady = true;
            Restart(job);
        }
        private void ShowPicker(Job job)
        {
            if (!CanRestart(job)) return;
            if (job.Choices == null || job.Choices.Count == 0) { Reparse(job); return; }
            selectedJob = job;
            Text("ChoiceTitle").Text = job.Name;
            Text("ChoiceTitle").ToolTip = job.Name;
            Text("Destination").Text = "保存到  " + job.Folder;
            Text("Destination").ToolTip = job.Folder;
            UI<Grid>("Main").IsEnabled = false;
            UI<Grid>("Picker").Visibility = Visibility.Visible;
            ListFormats(job.Selected != null ? job.Selected.Audio : job.Choices.All(c => c.Audio));
        }
        private void ListFormats(bool audio)
        {
            var options = selectedJob.Choices;
            foreach (bool type in new[] { false, true }) {
                var btn = Btn(type ? "AudioTab" : "VideoTab");
                int count = options.Count(x => x.Audio == type);
                btn.Content = (type ? "仅音频" : "视频 + 音频") + "   " + count;
                btn.IsEnabled = count != 0;
                btn.Background = audio == type ? new SolidColorBrush(Color.FromRgb(231,240,255)) : Brushes.Transparent;
                btn.Foreground = (Brush)Window.Resources[audio == type ? "Blue" : "Muted"];
            }
            var list = UI<ListBox>("Choices");
            var shown = options.Where(x => x.Audio == audio).ToList();
            list.ItemsSource = shown;
            list.SelectedItem = shown.FirstOrDefault(x => selectedJob.Selected != null && selectedJob.Selected.Id == x.Id) ?? shown.FirstOrDefault();
            if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
            Btn("Download").IsEnabled = shown.Count != 0;
            Text("QualityLabel").Text = audio ? "音频码率" : "分辨率 / 帧率";
            Text("ChoiceHelp").Text = audio
                ? "仅保存选中的原始音轨，不转码。不同语言、编码或码率可能对应不同格式 ID。"
                : "格式 ID 中的「+」表示视频和音频将自动合并。标有「约」的大小为估算值。";
        }
        private void ConfirmFormat()
        {
            var job = selectedJob;
            var chosen = UI<ListBox>("Choices").SelectedItem as Choice;
            if (job == null || chosen == null || !job.Choices.Contains(chosen)) return;
            try { chosen.Validate(); Store.Writable(job.Folder); }
            catch (Exception ex) {
                Text("ChoiceHelp").Text = "无法开始下载，请检查格式和目录。 " + ex.Message;
                return;
            }
            job.Selected = chosen;
            CloseDialog();
            Restart(job);
            if (accessBlocked) Note("已选择格式，处理验证后才会开始下载。", true);
        }
        private void SessionLabels()
        {
            Btn("SessionButton").Content = useProfile ? "专用会话" : sessionFile == null ? "访问设置" : "已选文件";
            Btn("Forget").IsEnabled = sessionFile != null || useProfile;
            Text("AccessNotice").Text = "";
            RefreshVerification();
        }
        private void RefreshVerification()
        {
            bool open = VerificationBrowser.IsOpen;
            bool ready = VerificationBrowser.HasProfile;
            bool file = sessionFile != null && !pendingProfile;
            bool retry = accessJob != null || accessBlocked;
            Btn("Visit").IsEnabled = !open;
            Btn("Visit").Content = open ? "等待关闭窗口…" : ready ? "重新打开专用窗口" : "打开专用验证窗口";
            UI<CheckBox>("Remember").IsEnabled = !file;
            Text("AccessMode").Text = file ? "已选择 YouTube 文件，本次运行有效。" :
                open ? "请在专用窗口完成验证，确认可以播放，然后关闭整个专用窗口。" :
                ready ? "专用窗口已关闭，可以使用本次会话。能否访问以解析结果为准。" :
                "尚未建立专用会话。请先打开上方窗口。";
            Btn("VerifyRetry").IsEnabled = file || (!open && ready);
            Btn("VerifyRetry").Content = (file ? "使用文件" : "使用专用会话") +
                (retry ? accessJob == null ? "并继续" : accessJob.Probing ? "并解析" : "并重试下载" : "");
            Btn("Anonymous").Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        }
        private void ShowAccess(Job job)
        {
            accessJob = job;
            pendingProfile = sessionFile == null;
            UI<CheckBox>("Remember").IsChecked = settings.RememberVerification;
            UI<Grid>("Main").IsEnabled = false;
            UI<Grid>("Access").Visibility = Visibility.Visible;
            Text("AccessReason").Text = job == null
                ? "轻载不会自动读取日常浏览器的登录信息。"
                : job.Details != null && job.Details.Contains("429") ? "YouTube 返回 429，请先暂停请求，稍后再试。" :
                job.LastAccess == "专用窗口" ? "上次使用专用会话仍未通过。请检查视频能否播放，必要时稍后再试。" :
                job.LastAccess == "手选文件" ? "上次选择的文件未通过验证。请换用专用窗口或更新文件。" :
                "在普通浏览器打开视频不会同步验证结果。请在下面的专用窗口中操作。";
            SessionLabels();
        }
        private void SelectSession()
        {
            var file = new OpenFileDialog {
                Title = "只选从 YouTube 导出的 Netscape cookies.txt，不要选浏览器数据库",
                Filter = "Netscape Cookies (*.txt)|*.txt",
                CheckFileExists = true, Multiselect = false, AddExtension = false
            };
            if (file.ShowDialog(Window) != true) return;
            try {
                LocalSession.ReadYouTube(file.FileName);
                sessionFile = file.FileName;
                useProfile = pendingProfile = settings.RememberVerification = false;
                UI<CheckBox>("Remember").IsChecked = false;
                Save();
                SessionLabels();
            } catch (Exception ex) { Text("AccessNotice").Text = ex.Message; }
        }
        private async void PublicTitle(Job job)
        {
            // Public oEmbed data never enables a download or supplies formats.
            try {
                var id = job.Id;
                string json = await images.GetStringAsync("https://www.youtube.com/oembed?format=json&url=" + Uri.EscapeDataString(job.Link));
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
                if (!jobs.Contains(job) || !job.NeedsSession || !String.IsNullOrEmpty(job.Title) || id != job.Id) return;
                if (data.ContainsKey("title")) job.Title = data["title"] as string;
                if (data.ContainsKey("thumbnail_url")) LoadCover(job, data["thumbnail_url"] as string);
                job.Refresh();
                if (!closing) Save();
            } catch { /* The original verification error remains the actionable result. */ }
        }
    }
}
