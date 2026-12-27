using System;
using System.Collections.Generic;
using System.Diagnostics;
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

        private bool WorkflowAction(string action)
        {
            switch (action) {
                case "video": ListFormats(false); break;
                case "audio": ListFormats(true); break;
                case "later": case "accessClose": CloseDialog(); break;
                case "download": ConfirmFormat(); break;
                case "access": ShowAccess(jobs.FirstOrDefault(x => x.NeedsSession)); break;
                case "visit":
                    if (accessJob != null && QueueRules.VideoId(accessJob.Link) == accessJob.Id)
                        Process.Start(new ProcessStartInfo(accessJob.Link) { UseShellExecute = true });
                    break;
                case "selectFile": SelectSession(); break;
                case "forget": sessionFile = null; SessionLabels(); break;
                case "accessRetry":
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
            Text("AccessMode").Text = sessionFile == null ? "当前使用匿名访问" : "本次运行已选择 YouTube 会话";
            Btn("SessionButton").Content = sessionFile == null ? "访问设置" : "已选会话";
            Btn("Forget").IsEnabled = sessionFile != null;
            Text("AccessNotice").Text = "";
        }
        private void ShowAccess(Job job)
        {
            accessJob = job;
            UI<Grid>("Main").IsEnabled = false;
            UI<Grid>("Access").Visibility = Visibility.Visible;
            Text("AccessReason").Text = job == null
                ? "使用与浏览器相同的网络。浏览器登录状态不会自动同步到轻载。"
                : (job.Details.Contains("429") ? "YouTube 返回 429，请暂停请求并稍后再试。 " : "") +
                  "请在浏览器中确认此视频可以播放并完成所需验证。浏览器登录状态不会自动同步。";
            Btn("Visit").Visibility = job == null ? Visibility.Collapsed : Visibility.Visible;
            Btn("VerifyRetry").Visibility = job == null && !accessBlocked ? Visibility.Collapsed : Visibility.Visible;
            Btn("VerifyRetry").Content = job == null ? "继续队列" : job.Probing ? "重新解析" : "重试下载";
            SessionLabels();
        }
        private void SelectSession()
        {
            var file = new OpenFileDialog {
                Title = "选择自己的 YouTube cookies.txt（仅本次运行使用）",
                Filter = "Netscape Cookies (*.txt)|*.txt",
                CheckFileExists = true, Multiselect = false, AddExtension = false
            };
            if (file.ShowDialog(Window) != true) return;
            try {
                LocalSession.ReadYouTube(file.FileName);
                sessionFile = file.FileName;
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
