using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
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
            Check(QueueRules.Next(jobs, 2, false) == null, "serialize metadata probes");
            jobs[0].Selected = new Choice { Id = "18", Container = "MP4" };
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
            Check(Runner.Explain("HTTP Error 429: Too Many Requests. Sign in to confirm").Contains("429") &&
                Runner.NeedsSession("Sign in to confirm you’re not a bot") && !Runner.NeedsSession("ERROR: video unavailable"), "429 and verification are actionable");
            var old = new JavaScriptSerializer().Deserialize<Job>("{\"State\":7,\"Details\":\"HTTP Error 429\"}");
            Check(old.NeedsSession && old.ActionText == "处理验证", "old failed tasks have an access action");
            var choices = SampleChoices();
            Check(choices.Count == 6 && choices.First().Id == "248+251" && choices.Single(c => c.Id == "137+140").Container == "MP4" &&
                choices.Count(x => x.Audio) == 2 && choices.Any(c => c.Id == "18"), "multiple resolutions, matched audio, combined streams, exclude DRM and storyboard");
            var noAudio = Formats.Read("[{\"format_id\":\"137\",\"height\":1080,\"vcodec\":\"h264\",\"acodec\":\"none\",\"ext\":\"mp4\"}]");
            Check(noAudio.Count == 0, "do not offer silent video as a combined file");
            var probe = new Job { Id = "DemoTest001", Folder = Store.Root };
            Check(Runner.Arguments(probe).Contains("--simulate") && !Runner.Arguments(probe).Contains("--no-simulate"), "no automatic download");
            probe.Selected = choices.First();
            Check(Runner.Arguments(probe).Contains("248+251") && Runner.Arguments(probe).Contains("--no-simulate"), "download uses selected format ID");
            SessionTest();
        }

        private static List<Choice> SampleChoices()
        {
            return Formats.Read(new JavaScriptSerializer().Serialize(new object[] {
                new {format_id="sb0", ext="mhtml", height=60, vcodec="images", acodec="none"},
                new {format_id="140", ext="m4a", vcodec="none", acodec="mp4a.40.2", abr=129, language="en", filesize=4194304},
                new {format_id="251", ext="webm", vcodec="none", acodec="opus", abr=153, language="en", filesize=5500000},
                new {format_id="18", ext="mp4", vcodec="avc1.64001F", acodec="mp4a.40.2", height=360, fps=30},
                new {format_id="136", ext="mp4", vcodec="avc1", acodec="none", height=720, fps=30, filesize=55000000},
                new {format_id="137", ext="mp4", vcodec="avc1", acodec="none", height=1080, fps=30, filesize=135000000},
                new {format_id="248", ext="webm", vcodec="vp9", acodec="none", height=1080, fps=60, filesize=125000000},
                new {format_id="demo", ext="mp4", vcodec="avc1", acodec="none", height=2160, has_drm=true}
            }));
        }

        private static void SessionTest()
        {
            string source = Path.Combine(Store.Temp, "example.txt");
            string sample = "# Netscape HTTP Cookie File\n.youtube.com\tTRUE\t/\tTRUE\t0\tTest\tplaceholder\n" +
                ".example.com\tTRUE\t/\tTRUE\t0\tTest\tother-site\n.youtube.com\tTRUE\t/\tTRUE\t1\tTest\texpired\n";
            File.WriteAllText(source, sample);
            string path;
            using (var session = new LocalSession(source)) {
                path = session.Path;
                var copy = File.ReadAllLines(path);
                Check(copy.Length == 2 && copy[1].Contains("placeholder"), "session restricts domain and expiry");
            }
            Check(File.ReadAllText(source) == sample && !File.Exists(path), "source preserved and temporary copy removed");
            File.Delete(source);
        }

        // Loopback only. The headless browser uses the test app's own new profile
        // and an invented test value. No browser belonging to the user is queried.
        private static void BrowserTest(string firefox)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            string site = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
            string marker = Guid.NewGuid().ToString("N");
            int authenticated = 0;
            var server = Task.Run(() => {
                while (true) {
                    try {
                        using (var client = listener.AcceptTcpClient())
                        using (var stream = client.GetStream()) {
                            stream.ReadTimeout = 4000;
                            var reader = new StreamReader(stream, Encoding.ASCII);
                            string request = reader.ReadLine() ?? "";
                            bool media = request.Contains("/fixture.mp4");
                            bool valid = false;
                            for (string line = reader.ReadLine(); !String.IsNullOrEmpty(line); line = reader.ReadLine())
                                if (line.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase) &&
                                    line.Contains("QingzaiFixture=" + marker)) valid = true;
                            if (media && valid) Interlocked.Increment(ref authenticated);
                            var body = media && valid ? File.ReadAllBytes(Path.Combine(Store.Root,"small.mp4")) :
                                Encoding.ASCII.GetBytes("<html><title>Local test</title><p>Fixture</p></html>");
                            string response = "HTTP/1.1 " + (media && !valid ? "403 Forbidden" : "200 OK") +
                                "\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n" +
                                (media ? "Content-Type: video/mp4" : "Content-Type: text/html\r\nSet-Cookie: QingzaiFixture=" + marker + "; Path=/; Max-Age=600") + "\r\n\r\n";
                            var header = Encoding.ASCII.GetBytes(response);
                            stream.Write(header, 0, header.Length);
                            if (!request.StartsWith("HEAD ")) stream.Write(body, 0, body.Length);
                        }
                    } catch (SocketException) { break; }
                    catch (ObjectDisposedException) { break; }
                    catch (IOException) { }
                }
            });
            try {
                var start = VerificationBrowser.StartInfo(firefox);
                start.Arguments += " --headless --screenshot " + Runner.Quote(Path.Combine(Store.Temp,"test-page.png")) + " " + site + "/";
                start.WindowStyle = ProcessWindowStyle.Hidden;
                using (var process = Process.Start(start)) {
                    Check(process.WaitForExit(30000) && process.ExitCode == 0, "isolated test browser opened and closed");
                }
                Check(!VerificationBrowser.IsOpen && VerificationBrowser.HasProfile, "verification profile available after closing");
                var options = VerificationBrowser.SessionArguments();
                Check(options.Length == 2 && options[0] == "--cookies-from-browser" &&
                    options[1] == "firefox:" + Path.Combine(Store.Data, "verification","youtube"), "only the dedicated profile is used");
                var test = new Job { Id = "DemoTest004", Folder = Store.Temp, Version = new Engines().Bundled };
                var source = options.Concat(new[] { "--proxy", "", "--", site + "/fixture.mp4" }).ToArray();
                var result = Runner.Execute(test, source, r => {}, CancellationToken.None);
                if (result.Error != null && authenticated == 0) throw new Exception(result.Error);
                Check(authenticated > 0, "yt-dlp reused the browser session on loopback without exporting a file");
                Check(!Directory.GetFiles(Store.Temp,"cookies-*.txt").Any(), "no cookie export");
            } finally {
                listener.Stop(); server.Wait(5000);
            }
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
            var first = (Job)rows.Items[0];
            first.Choices = SampleChoices();
            first.Title = "示例视频 · 格式选择测试";
            first.State = Stage.Ready; first.Refresh();
            window.UpdateLayout();
            FindButton(window,"act").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            var list = (ListBox)window.FindName("Choices");
            Check(list.IsVisible && list.Items.Count == 4 && ((Choice)list.SelectedItem).Id == "248+251", "video tab and recommended selection");
            Render(window, "formats");
            FindButton(window,"audio").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Check(list.Items.Count == 2 && ((Choice)list.SelectedItem).Audio, "switch to audio tab");
            list.SelectedIndex = 1;
            FindButton(window,"download").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(first.Selected.Id == "140" && first.State == Stage.Waiting, "confirmation queues only selected audio");
            var second = (Job)rows.Items[1];
            second.State = Stage.Error; second.Details = "HTTP Error 429: Too Many Requests";
            second.Reason = Runner.Explain(second.Details); second.Refresh();
            FindButton(window,"access").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Check(((Button)window.FindName("VerifyRetry")).IsVisible, "verification dialog for older task");
            Render(window, "access");
            FindButton(window,"accessClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            desktop.OpenPendingVerification();
            Check(((Button)window.FindName("VerifyRetry")).IsEnabled == VerificationBrowser.HasProfile, "no silent anonymous retry when a profile is missing");
            FindButton(window,"accessClose").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (Job j in rows.Items) { j.State = Stage.Paused; j.Refresh(); }
            window.Close();
            var restored = new Desktop();
            var restoredRows = (ListBox)restored.Window.FindName("Rows");
            Check(restoredRows.Items.Count == 2 && ((Job)restoredRows.Items[0]).Selected.Id == "140", "restored window queue and selection");
            restored.Window.Close();
            if (VerificationBrowser.HasProfile) {
                Store.Write("settings.json", new Settings());
                var optIn = new Desktop().Window;
                optIn.ShowInTaskbar = false; optIn.ShowActivated = false; optIn.Opacity = 0; optIn.Show();
                FindButton(optIn,"access").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var remember = (CheckBox)optIn.FindName("Remember");
                Check(remember.IsChecked == false, "session reuse across launches is opt-in");
                remember.IsChecked = true;
                FindButton(optIn,"accessRetry").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                optIn.Close();
                var next = new Desktop().Window;
                next.ShowInTaskbar = false; next.ShowActivated = false; next.Opacity = 0; next.Show();
                Check((string)((Button)next.FindName("SessionButton")).Content == "专用会话", "remember profile after restart");
                FindButton(next,"access").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                FindButton(next,"forget").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                next.Close();
                Check(!Store.Read<Settings>("settings.json").RememberVerification, "disconnect persists anonymous mode");
            }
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
                    new { url = new Uri(Path.Combine(Store.Root, "small.mp4")).AbsoluteUri, format_id = "small", vcodec = "mp4v", acodec = "aac", ext = "mp4", height = 90, width = 160, protocol = "file" },
                    new { url = new Uri(Path.Combine(Store.Root, "v.mp4")).AbsoluteUri, format_id = "v", vcodec = "mp4v", acodec = "none", ext = "mp4", protocol = "file", width = 320, height = 180 }
                }
            };
            string input = Path.Combine(folder,"input.json");
            File.WriteAllText(input, new JavaScriptSerializer().Serialize(fixture));
            var source = new[] { "--enable-file-urls", "--load-info-json", input };
            var reports = new List<Report>();
            var probe = Runner.Execute(job, source, reports.Add, CancellationToken.None);
            if (probe.Error != null) throw new Exception(probe.Error);
            Check(probe.Choices.Count == 3 && probe.Title == "测试 Video" && Directory.GetFiles(folder).Length == 1, "analyze without saving media");
            var video = probe.Choices.First(x => !x.Audio);
            var audio = probe.Choices.Single(x => x.Audio);
            Check(video.Id == "v+a" && video.Container == "MP4" && audio.Id == "a", "matched MP4 video and separate audio");
            job.Selected = video;
            reports.Clear();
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
            job.Selected = probe.Choices.Single(x => x.Id == "small");
            var small = Runner.Execute(job, source, reports.Add, CancellationToken.None);
            if (small.Error != null) throw new Exception(small.Error);
            psi.Arguments = "-v error -show_entries stream=codec_type,height -of compact " + Runner.Quote(small.FilePath);
            using (var p = Process.Start(psi)) {
                string info = p.StandardOutput.ReadToEnd(); p.WaitForExit();
                Check(p.ExitCode == 0 && info.Contains("height=90") && info.Contains("audio") &&
                    result.FilePath != small.FilePath && File.Exists(result.FilePath), "second resolution saved separately with audio");
            }
            job.Selected = audio;
            var solo = Runner.Execute(job, source, reports.Add, CancellationToken.None);
            if (solo.Error != null) throw new Exception(solo.Error);
            psi.Arguments = "-v error -show_entries stream=codec_type -of compact " + Runner.Quote(solo.FilePath);
            using (var p = Process.Start(psi)) {
                string info = p.StandardOutput.ReadToEnd(); p.WaitForExit();
                Check(p.ExitCode == 0 && !info.Contains("video") && info.Contains("audio") && solo.FilePath.EndsWith(".m4a"), "audio only M4A");
            }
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
                if (args.Length > 1) BrowserTest(args[1]);
                if (args.Length > 0 && args[0] == "True") Upgrade().GetAwaiter().GetResult();
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                WindowTest();
                app.Shutdown();
                return 0;
            } catch (Exception ex) { Console.WriteLine(ex); return 1; }
        }
    }
}
