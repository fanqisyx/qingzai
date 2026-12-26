using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Qingzai
{
    internal static class Tests
    {
        private static void Check(bool ok, string label)
        {
            if (!ok) throw new Exception(label);
            Console.WriteLine("OK    " + label);
        }

        private static void Rules()
        {
            int skipped;
            var jobs = new List<Job>();
            var invalid = QueueRules.Add(jobs, "https://www.youtube.com/watch?v=DemoTest001&list=a\nhttps://youtu.be/DemoTest001\n" +
                "https://m.youtube.com/shorts/DemoTest002\nhttps://youtube.com.evil.example/watch?v=DemoTest003\nhttps://www.youtube.com/playlist?list=123",
                Store.Root, out skipped);
            Check(jobs.Count == 2 && invalid.Count == 2 && skipped == 1, "canonical IDs, duplicate and host checks");
            jobs[0].State = Stage.Parsing;
            Check(QueueRules.Next(jobs, 1, false) == null && QueueRules.Next(jobs, 2, false) == jobs[1] &&
                QueueRules.Next(jobs, 3, true) == null, "serial, parallel and paused scheduling");
            jobs[0].State = Stage.Error;
            Check(QueueRules.Next(jobs, 1, false) == jobs[1], "failure frees slot");
            var r = Runner.ParseProgress("PROGRESS:{\"downloaded_bytes\": 15, \"total_bytes_estimate\": 40, \"eta\": 65}:none:opus");
            Check(r.Estimate && r.Total == 40 && r.Eta == "01:05" && r.Stream == "下载音频", "progress, estimates and audio");
            Check(Runner.ParseProgress("PROGRESS:{\"downloaded_bytes\":12}:a:b").Total == 0, "unknown total stays unknown");
            Check(Engines.Compare("2026.12.12.10","2026.12.12.2") > 0, "numeric revision comparison");
            Store.Write("save-test.json", new Settings { Jobs = jobs, Limit = 1 });
            var saved = Store.Read<Settings>("save-test.json");
            Check(saved.Limit == 1 && saved.Jobs[1].Id == jobs[1].Id && saved.Jobs[0].Folder == Store.Root, "settings round trip");
        }

        private static void WindowTest()
        {
            Store.Write("settings.json", new Settings());
            var desktop = new Desktop();
            var window = desktop.Window;
            window.ShowInTaskbar = false; window.ShowActivated = false; window.Opacity = 0;
            window.Show(); window.UpdateLayout();
            var links = (TextBox)window.FindName("Links");
            Check(links != null && ((ListBox)window.FindName("Rows")).Items.Count == 0, "WPF XAML and empty queue");
            Render(window, "empty");
            var hold = (Button)window.FindName("Hold");
            hold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            links.Text = "https://youtu.be/DemoTest001\nhttps://youtu.be/DemoTest001\nhttps://youtube.com/shorts/DemoTest002\nbad";
            var add = FindButton(window, "add");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            var rows = (ListBox)window.FindName("Rows");
            Check(rows.Items.Count == 2 && links.Text == "bad", "batch input via actual window");
            Render(window, "queue");
            foreach (Job j in rows.Items) { j.State = Stage.Paused; j.Refresh(); }
            window.Close();
            var restored = new Desktop();
            Check(((ListBox)restored.Window.FindName("Rows")).Items.Count == 2, "restored window queue");
            restored.Window.Close();
        }
        private static Button FindButton(DependencyObject parent, string tag)
        {
            var button = parent as Button;
            if (button != null && (string)button.Tag == tag) return button;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
                button = FindButton(VisualTreeHelper.GetChild(parent, i), tag);
                if (button != null) return button;
            }
            return null;
        }
        private static void Render(Window window, string name)
        {
            var ui = (FrameworkElement)window.Content;
            var image = new RenderTargetBitmap((int)ui.ActualWidth, (int)ui.ActualHeight, 96,96,PixelFormats.Pbgra32);
            image.Render(ui);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using (var file = File.Create(Path.Combine(Store.Root,name + ".png"))) png.Save(file);
        }

        private static void Integration()
        {
            string folder = Path.Combine(Store.Root,"下载 测试 " + Guid.NewGuid().ToString("N").Substring(0,6));
            Store.Writable(folder);
            var job = new Job { Id = "DemoTest001", Version = new Engines().Bundled, Folder = folder };
            var fixture = new {
                id = job.Id, title = "测试 Video", webpage_url = "https://example.invalid/test", extractor_key = "Generic", extractor = "generic", is_live = false,
                formats = new object[] {
                    new { url = new Uri(Path.Combine(Store.Root, "a.m4a")).AbsoluteUri, format_id = "a", vcodec = "none", acodec = "aac", ext = "m4a", protocol = "file" },
                    new { url = new Uri(Path.Combine(Store.Root, "v.mp4")).AbsoluteUri, format_id = "v", vcodec = "mp4v", acodec = "none", ext = "mp4", protocol = "file", width = 320, height = 180 }
                }
            };
            string input = Path.Combine(folder,"input.json");
            File.WriteAllText(input, new JavaScriptSerializer().Serialize(fixture));
            var source = new[] { "--enable-file-urls", "--load-info-json", input };
            var reports = new List<Report>();
            var result = Runner.Execute(job, source, reports.Add, CancellationToken.None);
            if (result.Error != null) throw new Exception(result.Error);
            Check(!result.Existing && File.Exists(result.FilePath) && result.Size > 0 && result.FilePath.Contains("测试 Video"), "real yt-dlp output in Unicode path");
            foreach (var report in reports) Console.WriteLine("{0}: {1} {2} {3}", report.State, report.Title, report.Stream, report.Received);
            Check(reports.Any(r => r.State == Stage.Merging), "merge events");
            Check(reports.Any(r => r.Stream == "下载音频") && reports.Any(r => r.Stream == "下载视频"), "both media streams");
            Check(reports.Any(r => r.Title == "测试 Video"), "source title");
            var psi = new ProcessStartInfo(Path.Combine(Store.Tools, "ffprobe.exe"), "-v error -show_entries stream=codec_type -of compact " + Runner.Quote(result.FilePath)) {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
            };
            using (var p = Process.Start(psi)) {
                string info = p.StandardOutput.ReadToEnd(); p.WaitForExit();
                Check(p.ExitCode == 0 && info.Contains("video") && info.Contains("audio"), "FFprobe confirms two streams");
            }
            DateTime before = File.GetLastWriteTimeUtc(result.FilePath);
            var again = Runner.Execute(job, source, reports.Add, CancellationToken.None);
            Check(again.Existing && again.FilePath == result.FilePath && File.GetLastWriteTimeUtc(result.FilePath) == before, "existing file is not overwritten");
            using (var cts = new CancellationTokenSource(100)) {
                bool stopped = false;
                try { Runner.Execute(job,source,reports.Add,cts.Token); } catch (OperationCanceledException) { stopped = true; }
                Check(stopped, "canceled subprocess");
            }
        }
        private static async Task Upgrade()
        {
            const string old = "2026.12.06";
            Store.Write("engine.json", new Selection { Current = old });
            var engines = new Engines();
            var release = await Engines.Check();
            string tag = release.tag_name;
            var target = Engines.Exe(tag);
            if (Engines.Compare(tag, old) <= 0) throw new Exception("Expected a newer release");
            if (File.Exists(target)) {
                string temp = Path.Combine(Store.Temp, "saved-" + Guid.NewGuid().ToString("N"));
                Directory.Move(Path.GetDirectoryName(target), temp);
            }
            await engines.Install(release, new Progress<string>());
            Check(new Engines().Active.Current == tag && engines.Active.Previous == old, "official update with SHA-256 and version check");
            engines.Rollback();
            Check(new Engines().Active.Current == old, "offline rollback after restart");
            string checksum = Path.Combine(Engines.Home,tag,"sha256.txt");
            string actual = File.ReadAllText(checksum);
            bool rejected = false;
            try {
                File.WriteAllText(checksum, new string('0',64));
                try { engines.Rollback(); } catch (InvalidDataException) { rejected = true; }
                Check(rejected && new Engines().Active.Current == old, "reject corrupt engine without changing selection");
            } finally { File.WriteAllText(checksum, actual); }
            engines.Rollback();
            Check(engines.Active.Current == tag, "offline reactivation");
        }
        [STAThread]
        public static int Main(string[] args)
        {
            try {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                Store.Init();
                Store.Write("engine.json", new Selection());
                Rules();
                Integration();
                if (args.Length > 0 && args[0] == "True") Upgrade().GetAwaiter().GetResult();
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                WindowTest();
                app.Shutdown();
                return 0;
            } catch (Exception ex) { Console.WriteLine(ex); return 1; }
        }
    }
}
