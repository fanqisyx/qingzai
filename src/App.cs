using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Qingzai
{
    internal class App
    {
        [STAThread]
        public static void Main(string[] args)
        {
            try {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                ServicePointManager.DefaultConnectionLimit = 12;
                Store.Init();
                using (var instance = new FileStream(Path.Combine(Store.Data, "running.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) {
                    LocalSession.ClearInterrupted();
                    var app = new Application();
                    var main = new Desktop();
                    if (args.Length == 1 && args[0] == "--verify")
                        main.Window.Loaded += (s,e) => main.OpenPendingVerification();
                    app.Run(main.Window);
                }
            } catch (Exception ex) {
                MessageBox.Show("轻载无法启动。请确认没有重复打开，程序目录可写，且已完整解压。\n\n" + ex.Message, "轻载");
            }
        }
    }

    internal partial class Desktop
    {
        public readonly Window Window;
        private readonly Settings settings;
        private readonly List<Job> jobs;
        private readonly Engines engines;
        private readonly Dictionary<Job, CancellationTokenSource> running = new Dictionary<Job, CancellationTokenSource>();
        private readonly HashSet<Job> canceling = new HashSet<Job>();
        private readonly DispatcherTimer clock = new DispatcherTimer();
        private static readonly HttpClient images = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 3000000 };
        private bool held, closing, updating;
        private string filter = "all";
        private Release release;
        private T UI<T>(string name) where T : FrameworkElement { return (T)Window.FindName(name); }
        private TextBox Input { get { return UI<TextBox>("Links"); } }
        private Button Btn(string name) { return UI<Button>(name); }
        private TextBlock Text(string name) { return UI<TextBlock>(name); }
        private ListBox Rows { get { return UI<ListBox>("Rows"); } }

        public Desktop()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Window = (Window)XamlReader.Load(stream);
            engines = new Engines();
            settings = Store.Read<Settings>("settings.json");
            useProfile = settings.RememberVerification;
            Btn("SessionButton").Content = useProfile ? "专用会话" : "访问设置";
            if (String.IsNullOrEmpty(settings.Folder)) settings.Folder = Path.Combine(Store.Root, "Downloads");
            if (settings.Limit < 1 || settings.Limit > 3) settings.Limit = 2;
            jobs = settings.Jobs;
            foreach (var job in jobs) {
                if (job.Pending && !job.Ready) job.State = Stage.Paused;
                if (job.NeedsSession) job.Reason = Runner.Explain(job.Details);
            }
            if (jobs.Any(j => j.NeedsSession)) Note("有任务需要 YouTube 验证。请点击任务旁的「处理验证」，避免频繁重试。", true);
            Window.AddHandler(Button.ClickEvent, new RoutedEventHandler(OnButton));
            Window.Closing += OnClosing;
            Window.PreviewKeyDown += (s,e) => {
                if (UI<Grid>("Picker").IsVisible || UI<Grid>("Access").IsVisible) {
                    if (e.Key == Key.Escape) { e.Handled = true; CloseDialog(); }
                    return;
                }
                if (UI<Grid>("Overlay").IsVisible) {
                    if (e.Key == Key.Escape && !updating) ShowVersions(false);
                    return;
                }
                if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) {
                    e.Handled = true;
                    Add();
                }
            };
            Input.TextChanged += (s,e) => Text("Hint").Visibility = Input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Window.ContentRendered += (s,e) => Input.Focus();
            clock.Interval = TimeSpan.FromMilliseconds(600);
            clock.Tick += (s,e) => {
                Summary();
                if (UI<Grid>("Access").IsVisible) RefreshVerification();
            };
            clock.Start();
            Refresh();
            EngineLabels();
            try {
                Engines.VerifyLocal(engines.Active.Current, false);
                foreach (string name in new[] {"deno.exe","ffmpeg.exe","ffprobe.exe"})
                    if (!File.Exists(Path.Combine(Store.Tools, name))) throw new IOException("缺少 " + name);
            } catch (Exception ex) {
                UI<System.Windows.Shapes.Ellipse>("EngineLight").Fill = Brushes.IndianRed;
                Note("组件检查未通过，请恢复便携包或切换版本。 " + ex.Message, true);
            }
        }

        private void Note(string message, bool warning = false)
        {
            var note = Text("Note");
            note.Visibility = String.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
            note.Text = message;
            note.Foreground = warning ? Brushes.Firebrick : Brushes.SteelBlue;
        }
        private bool Save()
        {
            try { Store.Write("settings.json", settings); return true; }
            catch (Exception ex) { Note("保存队列失败，请检查程序目录。 " + ex.Message, true); return false; }
        }
        private void Summary()
        {
            int active = jobs.Count(j => j.Busy), waiting = jobs.Count(j => j.State == Stage.Waiting);
            Text("Speed").Text = "↓  " + Job.Bytes(jobs.Where(j => j.State == Stage.Running).Sum(j => j.Speed)) + "/s";
            int ready = jobs.Count(j => j.Ready);
            Text("Summary").Text = held ? "队列已暂停" : accessBlocked ? "已暂停新请求，请处理验证" :
                (active + waiting == 0 ? (ready > 0 ? ready + " 项待选择格式" : "队列空闲") :
                active + " 项进行中，" + waiting + " 项等待中" + (ready > 0 ? "，" + ready + " 项待选择" : ""));
        }
        private void Tab(string name, string caption, int count)
        {
            var button = Btn(name);
            bool selected = button.Tag.ToString() == filter;
            button.Background = selected ? new SolidColorBrush(Color.FromRgb(235,242,255)) : Brushes.Transparent;
            button.Foreground = selected ? (Brush)Window.Resources["Blue"] : (Brush)Window.Resources["Muted"];
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            button.Content = caption + "   " + count;
        }
        private void Refresh()
        {
            var shown = jobs.Where(j => filter == "all" || (filter == "busy" && j.Pending && !j.Ready) || (filter == "ready" && j.Ready) ||
                (filter == "done" && j.State == Stage.Done) || (filter == "failed" && j.State == Stage.Error)).ToList();
            if (Rows.ItemsSource == null || !Rows.Items.Cast<Job>().SequenceEqual(shown)) Rows.ItemsSource = shown;
            UI<StackPanel>("Empty").Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            Text("EmptyTitle").Text = jobs.Count == 0 ? "粘贴第一条视频链接" : "这里还没有任务";
            Text("EmptyTip").Text = jobs.Count == 0 ? "先解析链接，再选择视频清晰度或仅音频，确认后才会下载" : "点击「全部任务」查看其他下载";
            Text("Folder").Text = settings.Folder;
            Text("Folder").ToolTip = settings.Folder;
            Btn("Limit").Content = settings.Limit + " 项  ⌄";
            Tab("All", "全部任务", jobs.Count);
            Tab("Ready", "待选择", jobs.Count(j => j.Ready));
            Tab("Busy", "进行中", jobs.Count(j => j.Pending && !j.Ready));
            Tab("Done", "已完成", jobs.Count(j => j.State == Stage.Done));
            Tab("Failed", "失败", jobs.Count(j => j.State == Stage.Error));
            Btn("Hold").Content = accessBlocked ? "处理验证" : held ? "▷  全部继续" : "Ⅱ  全部暂停";
            Btn("Hold").IsEnabled = accessBlocked || held || jobs.Any(CanPause);
            Btn("Clear").IsEnabled = jobs.Any(j => j.State == Stage.Done);
            Summary();
        }

        private void OnButton(object sender, RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            if (button == null || button.Tag == null) return;
            string action = button.Tag.ToString();
            var job = button.DataContext as Job;
            try {
                if (WorkflowAction(action)) return;
                switch (action) {
                    case "paste":
                        var value = Clipboard.GetText().Trim();
                        if (value.Length > 0) Input.AppendText((Input.Text.Length == 0 ? "" : Environment.NewLine) + value);
                        Input.Focus(); Input.CaretIndex = Input.Text.Length; break;
                    case "add": Add(); break;
                    case "folder": PickFolder(null); break;
                    case "limit":
                        var menu = new ContextMenu();
                        for (int i = 1; i <= 3; i++) {
                            int n = i;
                            AddItem(menu, n == 1 ? "1 项 · 顺序下载" : n + " 项", () => {
                                settings.Limit = n;
                                Note(jobs.Count(x => x.Busy) > n ? "正在下载的任务会继续，后续按新上限启动。" : "");
                                Schedule();
                            });
                        }
                        OpenMenu(menu, button); break;
                    case "all": case "busy": case "ready": case "done": case "failed": filter = action; Refresh(); break;
                    case "hold":
                        if (accessBlocked) ShowAccess(jobs.FirstOrDefault(j => j.NeedsSession));
                        else ToggleHold();
                        break;
                    case "act":
                        if (job.Ready) ShowPicker(job);
                        else if (job.NeedsSession) ShowAccess(job);
                        else if (job.State == Stage.Done) Locate(job);
                        else if (CanPause(job)) { Stop(job, false); Schedule(); }
                        else Restart(job);
                        break;
                    case "more": Options(button, job); break;
                    case "clear": jobs.RemoveAll(x => x.State == Stage.Done); filter = "all"; Refresh(); Save(); break;
                    case "versions": ShowVersions(true); break;
                    case "dismiss": ShowVersions(false); break;
                    case "check": case "install": case "rollback": Update(action); break;
                }
            } catch (Exception ex) { Note(ex.Message, true); }
        }

        private void Add()
        {
            if (String.IsNullOrWhiteSpace(Input.Text)) { Note("请先输入 YouTube 视频链接。", true); Input.Focus(); return; }
            int before = jobs.Count, skipped;
            var invalid = QueueRules.Add(jobs, Input.Text, settings.Folder, out skipped);
            Input.Text = String.Join(Environment.NewLine, invalid);
            int added = jobs.Count - before;
            Note("已加入解析队列 " + added + " 项" + (skipped > 0 ? "，跳过 " + skipped + " 项重复链接" : "") +
                 (invalid.Count > 0 ? "，输入框中有 " + invalid.Count + " 行需要修改" : "") +
                 (accessBlocked ? "。请先处理验证。" : held ? "。队列已暂停，点击「全部继续」开始解析。" : ""), invalid.Count > 0);
            if (added > 0) {
                if (added == 1) jobs.Last().OpenWhenReady = true;
                filter = "all";
                Schedule();
                Rows.ScrollIntoView(jobs.Last());
            }
            Input.Focus();
        }

        private void PickFolder(Job job)
        {
            using (var dialog = new Forms.FolderBrowserDialog()) {
                dialog.Description = job == null ? "选择新任务的保存位置" : "更改此任务的保存位置";
                dialog.SelectedPath = job == null ? settings.Folder : job.Folder;
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                Store.Writable(dialog.SelectedPath);
                if (job == null) settings.Folder = dialog.SelectedPath;
                else { job.Folder = dialog.SelectedPath; job.Refresh(); }
                Note(job == null ? "之后添加的任务将保存到新目录。" : "已更改此任务的目录，可以重试。");
                Refresh(); Save();
            }
        }
        private void AddItem(ContextMenu menu, string text, Action action)
        {
            var item = new MenuItem { Header = text, Padding = new Thickness(8,6,12,6) };
            item.Click += (s,e) => { try { action(); } catch (Exception ex) { Note(ex.Message, true); } };
            menu.Items.Add(item);
        }
        private static void OpenMenu(ContextMenu menu, Button button)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
        private void Options(Button b, Job job)
        {
            var menu = new ContextMenu();
            AddItem(menu, "任务详情", () => MessageBox.Show(Window, job.Name + "\n\n" + job.Link + "\n" +
                job.Status + "   " + job.Info + "\n" + (job.FilePath ?? job.Folder) +
                (job.Selected == null ? "" : "\n已选  " + job.Selected.Label + "  [" + job.Selected.Id + "]") + "\n下载引擎  " +
                (job.Version ?? "启动时确定") + (String.IsNullOrEmpty(job.Details) ? "" : "\n\n" + job.Details), "任务详情"));
            if (!job.Busy && job.State != Stage.Waiting) {
                if (!job.Ready && job.Choices != null && job.Choices.Count > 0) AddItem(menu, "重新选择格式", () => ShowPicker(job));
                AddItem(menu, "重新解析", () => Reparse(job));
            }
            if (job.Ready || job.State == Stage.Error || job.State == Stage.Paused) AddItem(menu, "更改此任务的目录", () => PickFolder(job));
            if (CanPause(job) || job.State == Stage.Paused) AddItem(menu, "取消任务", () => {
                if (MessageBox.Show(Window, "确认取消此任务？已下载的分片将保留。", "取消任务", MessageBoxButton.YesNo) == MessageBoxResult.Yes &&
                    (CanPause(job) || job.State == Stage.Paused)) { Stop(job, true); Schedule(); }
            });
            if (!job.Pending || job.Ready) AddItem(menu, "移除记录", () => {
                if (!job.Pending || job.Ready) {
                    jobs.Remove(job);
                    if (!jobs.Any(x => x.NeedsSession)) accessBlocked = false;
                    Refresh(); Save();
                }
            });
            OpenMenu(menu,b);
        }
        private void Locate(Job job)
        {
            if (!File.Exists(job.FilePath)) { Note("文件已移动或删除。", true); return; }
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                "/select," + Runner.Quote(job.FilePath)) { UseShellExecute = false });
        }

        private static bool CanPause(Job j)
        {
            return j.State == Stage.Waiting || j.State == Stage.Parsing || j.State == Stage.Running;
        }
        private void ToggleHold()
        {
            held = !held;
            foreach (var j in jobs) {
                if (held && CanPause(j)) { j.Held = true; Stop(j, false); }
                else if (!held && j.Held && j.State == Stage.Paused) { j.Held = false; j.State = Stage.Waiting; j.Refresh(); }
            }
            Note(held ? "已暂停调度，正在合并的文件将继续处理。" : "");
            Schedule();
        }
        private void Restart(Job job)
        {
            if (job.Busy) return;
            if (jobs.Any(x => x != job && x.Pending && x.Id == job.Id)) { Note("队列中已有相同视频。", true); return; }
            job.State = Stage.Waiting;
            job.Held = false;
            job.Refresh();
            filter = "all";
            Note(held ? "已排队，点击「全部继续」开始。" : "");
            Schedule();
        }
        private void Stop(Job job, bool cancel)
        {
            CancellationTokenSource cts;
            if (cancel) job.Held = false;
            if (running.TryGetValue(job, out cts)) {
                if (cancel) canceling.Add(job);
                job.State = Stage.Stopping;
                cts.Cancel();
            } else job.State = cancel ? Stage.Canceled : Stage.Paused;
            job.Refresh();
        }
        private void Schedule()
        {
            Job j;
            while (!closing && !accessBlocked && (j = QueueRules.Next(jobs, settings.Limit, held)) != null) Start(j);
            Refresh();
            Save();
        }

        private async void Start(Job job)
        {
            var cts = new CancellationTokenSource();
            running.Add(job, cts);
            job.State = Stage.Parsing;
            job.Details = job.Reason = job.FilePath = null;
            job.Speed = job.Received = job.Total = 0;
            job.Version = engines.Active.Current;
            job.Refresh();
            try {
                Action<Report> report = info => Window.Dispatcher.InvokeAsync(() => {
                    CancellationTokenSource owner;
                    if (!running.TryGetValue(job, out owner) || owner != cts || cts.IsCancellationRequested) return;
                    if (!String.IsNullOrWhiteSpace(info.Title)) job.Title = info.Title;
                    if (info.Thumbnail != null && job.Cover == null) LoadCover(job, info.Thumbnail);
                    job.State = info.State;
                    job.Received = info.Received; job.Total = info.Total; job.Estimate = info.Estimate;
                    job.Speed = info.Speed; job.Eta = info.Eta; job.Stream = info.Stream;
                    job.Refresh();
                });
                string session = sessionFile;
                bool profile = useProfile;
                job.LastAccess = profile ? "专用窗口" : session == null ? "匿名" : "手选文件";
                var result = await Task.Run(() => Runner.Run(job, report, cts.Token, session, profile));
                cts.Token.ThrowIfCancellationRequested();
                if (result.Error != null) {
                    job.State = Stage.Error;
                    job.Details = result.Error; job.Reason = Runner.Explain(result.Error);
                    if (job.NeedsSession) {
                        accessBlocked = true;
                        Note(job.LastAccess + "访问未通过验证。已暂停新请求，请点击「处理验证」。", true);
                        if (String.IsNullOrEmpty(job.Title) && !result.Error.Contains("429")) PublicTitle(job);
                    }
                } else if (job.Probing) {
                    job.Title = result.Title ?? job.Title;
                    job.Duration = result.Duration;
                    job.Choices = result.Choices;
                    job.State = Stage.Ready;
                    if (String.IsNullOrWhiteSpace(Input.Text)) Note("解析完成。选择格式并点击「开始下载」后才会保存文件。");
                } else {
                    job.State = Stage.Done;
                    job.FilePath = result.FilePath; job.Size = result.Size; job.Existing = result.Existing;
                }
            } catch (Exception ex) {
                job.State = Stage.Error; job.Reason = ex.Message; job.Details = ex.Message;
                if (job.NeedsSession) { accessBlocked = true; Note(job.Reason, true); }
            } finally {
                if (cts.IsCancellationRequested && job.State != Stage.Done) {
                    job.State = canceling.Contains(job) ? Stage.Canceled : Stage.Paused;
                    job.Details = job.Reason = null;
                    if (!held && job.Held && !closing) { job.State = Stage.Waiting; job.Held = false; }
                }
                running.Remove(job); canceling.Remove(job); cts.Dispose();
                job.Refresh();
                Schedule();
                if (job.Ready && job.OpenWhenReady && !closing && UI<Grid>("Main").IsEnabled) ShowPicker(job);
                job.OpenWhenReady = false;
                if (closing && running.Count == 0) Window.Close();
            }
        }
        private async void LoadCover(Job job, string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || uri.Scheme != "https" ||
                !uri.Host.EndsWith(".ytimg.com", StringComparison.OrdinalIgnoreCase)) return;
            try {
                byte[] data = await images.GetByteArrayAsync(uri);
                var bitmap = new BitmapImage();
                using (var stream = new MemoryStream(data)) {
                    bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 240; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze();
                }
                job.Cover = bitmap; job.Refresh();
            } catch { /* A missing thumbnail must not affect the download. */ }
        }

        private void EngineLabels()
        {
            string current = engines.Active.Current;
            Text("EngineTag").Text = "yt-dlp  " + current + "   ▾";
            Text("Current").Text = "当前使用    yt-dlp " + current;
            bool hasPrevious = !String.IsNullOrEmpty(engines.Active.Previous);
            Text("Prior").Text = hasPrevious ? "上次使用    yt-dlp " + engines.Active.Previous + "   ·   本地可用" : "Windows x64   ·   官方稳定版";
            Btn("Back").Visibility = hasPrevious ? Visibility.Visible : Visibility.Collapsed;
            Btn("Back").Content = hasPrevious && Engines.Compare(engines.Active.Previous,current)>0 ? "启用本地新版" : "切回上一版";
            Btn("Install").Visibility = release != null && Engines.Compare(release.tag_name, current)>0 &&
                release.tag_name != engines.Active.Previous ? Visibility.Visible : Visibility.Collapsed;
            foreach (var key in new[] { "Check", "Dismiss", "Install", "Back" }) Btn(key).IsEnabled = !updating;
        }
        private void ShowVersions(bool open)
        {
            UI<Grid>("Overlay").Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            UI<Grid>("Main").IsEnabled = !open;
            if (open) {
                Text("UpdateInfo").Text = "从 GitHub 检查 yt-dlp 最新稳定版。下载后自动验证文件和版本号。";
                release = null;
                EngineLabels();
            }
        }
        private async void Update(string action)
        {
            if (updating) return;
            if (!UI<Grid>("Overlay").IsVisible) ShowVersions(true);
            var info = Text("UpdateInfo");
            updating = true; EngineLabels();
            try {
                if (action == "check") {
                    info.Text = "正在检查 GitHub…";
                    release = await Engines.Check();
                    int order = Engines.Compare(release.tag_name, engines.Active.Current);
                    info.Text = order == 0 ? "已是最新稳定版。" : order < 0 ? "当前版本高于远端版本，已保持不变。" :
                        "发现新版 " + release.tag_name + (release.tag_name == engines.Active.Previous ? "，已保存在本地，可直接启用。" : "，可以下载并启用。");
                } else {
                    info.Text = "正在验证引擎…";
                    if (action == "rollback") await Task.Run(() => engines.Rollback());
                    else {
                        var progress = new Progress<string>(message => { if (updating) info.Text = message; });
                        await Task.Run(() => engines.Install(release, progress));
                    }
                    UI<System.Windows.Shapes.Ellipse>("EngineLight").Fill = Brushes.MediumSeaGreen;
                    release = null;
                    info.Text = "已启用 " + engines.Active.Current + "，原版本保留在本地。";
                }
            } catch (Exception ex) {
                info.Text = "操作失败，原版本保持不变。 " + ex.GetBaseException().Message;
            } finally { updating = false; EngineLabels(); }
        }
        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (updating) { e.Cancel = true; MessageBox.Show(Window, "请等引擎检查或安装结束后再退出。", "轻载"); return; }
            if (closing) { e.Cancel = running.Count > 0; return; }
            if (jobs.Any(j => j.Busy || j.State == Stage.Waiting) &&
                MessageBox.Show(Window, "退出会暂停未完成的任务，正在合并的文件将先完成。下次打开可点击继续。", "退出轻载",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) { e.Cancel = true; return; }
            closing = true;
            clock.Stop();
            foreach (var job in jobs.Where(CanPause)) Stop(job, false);
            Save();
            if (running.Count > 0) {
                e.Cancel = true;
                Window.IsEnabled = false;
                Note("正在等待进程退出…");
            }
        }
    }
}
