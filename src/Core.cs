using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Qingzai
{
    internal static class Store
    {
        public static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
        public static readonly string Data = Path.Combine(Root, "data");
        public static readonly string Tools = Path.Combine(Root, "tools");
        public static string Temp { get { return Path.Combine(Data, "temp"); } }

        public static void Init()
        {
            Directory.CreateDirectory(Temp);
            Environment.SetEnvironmentVariable("TEMP", Temp);
            Environment.SetEnvironmentVariable("TMP", Temp);
            Environment.SetEnvironmentVariable("DENO_DIR", Path.Combine(Data, "deno"));
            Environment.SetEnvironmentVariable("DENO_NO_UPDATE_CHECK", "1");
            Environment.SetEnvironmentVariable("DENO_NO_PROMPT", "1");
        }

        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        }

        public static T Read<T>(string file) where T : class, new()
        {
            string path = Path.Combine(Data, file);
            return File.Exists(path) ? Serializer().Deserialize<T>(File.ReadAllText(path)) ?? new T() : new T();
        }

        public static void Write(string file, object value)
        {
            string path = Path.Combine(Data, file);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(temp, Serializer().Serialize(value), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static void Writable(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) throw new IOException("请选择完整的下载路径。");
            Directory.CreateDirectory(path);
            string probe = Path.Combine(path, ".qingzai-" + Guid.NewGuid().ToString("N"));
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        }
    }

    public class Settings
    {
        public string Folder = "";
        public int Limit = 2;
        public bool RememberVerification;
        public List<Job> Jobs = new List<Job>();
    }

    // Keep the numeric values of all 0.1 states stable for saved queues.
    public enum Stage { Waiting, Parsing, Running, Merging, Stopping, Paused, Done, Error, Canceled, Ready }

    public class Job : INotifyPropertyChanged
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Folder { get; set; }
        public Stage State { get; set; }
        public string FilePath { get; set; }
        public string Version { get; set; }
        public string Reason { get; set; }
        public string Details { get; set; }
        public double Size { get; set; }
        public bool Existing { get; set; }
        public List<Choice> Choices { get; set; }
        public Choice Selected { get; set; }
        public string Duration { get; set; }
        public string LastAccess { get; set; }
        [ScriptIgnore] public bool OpenWhenReady { get; set; }
        [ScriptIgnore] public bool NeedsSession { get { return State == Stage.Error && Runner.NeedsSession(Details); } }
        [ScriptIgnore] public bool Ready { get { return State == Stage.Ready; } }
        [ScriptIgnore] public bool Probing { get { return Selected == null; } }

        [ScriptIgnore] public double Total { get; set; }
        [ScriptIgnore] public double Received { get; set; }
        [ScriptIgnore] public double Speed { get; set; }
        [ScriptIgnore] public string Eta { get; set; }
        [ScriptIgnore] public bool Estimate { get; set; }
        [ScriptIgnore] public string Stream { get; set; }
        [ScriptIgnore] public ImageSource Cover { get; set; }
        [ScriptIgnore] public bool Held { get; set; }
        [ScriptIgnore] public bool Busy { get { return State >= Stage.Parsing && State <= Stage.Stopping; } }
        [ScriptIgnore] public bool Pending { get { return Ready || Busy || State == Stage.Waiting || State == Stage.Paused; } }
        [ScriptIgnore] public string Link { get { return "https://www.youtube.com/watch?v=" + Id; } }
        [ScriptIgnore] public string Name { get { return String.IsNullOrWhiteSpace(Title) ? "YouTube  ·  " + Id : Title; } }
        [ScriptIgnore] public string Status {
            get {
                switch (State) {
                    case Stage.Waiting: return Probing ? "等待解析" : "等待下载";
                    case Stage.Parsing: return Probing ? "解析中" : "准备下载";
                    case Stage.Ready: return "待选择";
                    case Stage.Running: return String.IsNullOrEmpty(Stream) ? "下载中" : Stream;
                    case Stage.Merging: return "正在合并或处理";
                    case Stage.Stopping: return "正在停止";
                    case Stage.Paused: return "已暂停";
                    case Stage.Error: return Probing ? "解析失败" : "下载失败";
                    case Stage.Canceled: return "已取消";
                    default: return Existing ? "文件已存在" : "已完成";
                }
            }
        }
        [ScriptIgnore] public string Info {
            get {
                if (State == Stage.Error) return Reason;
                if (Ready) return (String.IsNullOrEmpty(Duration) ? "" : Duration + "   ·   ") +
                    Choices.Count(c => !c.Audio) + " 种视频   ·   " + Choices.Count(c => c.Audio) + " 种音频";
                if (State == Stage.Done) return Path.GetExtension(FilePath).TrimStart('.').ToUpperInvariant() + "   ·   " + Bytes(Size);
                if (State != Stage.Running) return Selected == null ? Folder : Selected.Label;
                return Bytes(Received) + (Total > 0 ? " / " + (Estimate ? "约 " : "") + Bytes(Total) : "") +
                    (Speed > 0 ? "     ↓ " + Bytes(Speed) + "/s" : "") + (String.IsNullOrEmpty(Eta) ? "" : "     剩余 " + Eta);
            }
        }
        [ScriptIgnore] public string Color { get { return State == Stage.Done ? "#078765" : State == Stage.Error ? "#C53E3E" : Busy || Ready ? "#275FF2" : "#65748C"; } }
        [ScriptIgnore] public double Progress { get { return Total > 0 ? Math.Min(100, 100 * Received / Total) : 0; } }
        [ScriptIgnore] public bool Unknown { get { return State != Stage.Running || Total <= 0; } }
        [ScriptIgnore] public string Percent { get { return Unknown ? "" : (Estimate ? "约 " : "") + Math.Floor(Progress) + "%"; } }
        [ScriptIgnore] public Visibility Bar { get { return Busy ? Visibility.Visible : Visibility.Collapsed; } }
        [ScriptIgnore] public Visibility ActionVisible { get { return State == Stage.Merging || State == Stage.Stopping ? Visibility.Collapsed : Visibility.Visible; } }
        [ScriptIgnore] public string ActionText {
            get {
                if (State == Stage.Done) return "定位";
                if (Ready) return "选择格式";
                if (NeedsSession) return "处理验证";
                if (State == Stage.Paused) return "继续";
                if (State == Stage.Error || State == Stage.Canceled) return Probing ? "重新解析" : "重试下载";
                return "暂停";
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        public void Refresh()
        {
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(""));
        }
        public static string Bytes(double value)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int index = 0;
            while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
            return value.ToString("0.#") + " " + units[index];
        }
    }

    internal static class QueueRules
    {
        public static string VideoId(string line)
        {
            Uri uri;
            if (!line.Contains("://")) line = "https://" + line;
            if (!Uri.TryCreate(line, UriKind.Absolute, out uri) || !uri.IsDefaultPort ||
                uri.UserInfo.Length > 0 || (uri.Scheme != "https" && uri.Scheme != "http")) return null;
            string path = uri.AbsolutePath.TrimEnd('/');
            string id = null;
            if (uri.Host == "youtu.be") id = path.TrimStart('/');
            else if (uri.Host == "youtube.com" || uri.Host == "www.youtube.com" || uri.Host == "m.youtube.com") {
                if (path == "/watch") id = HttpUtility.ParseQueryString(uri.Query)["v"];
                if (path.StartsWith("/shorts/", StringComparison.Ordinal)) id = path.Substring(8);
            }
            return Regex.IsMatch(id ?? "", @"\A[A-Za-z0-9_-]{11}\z") ? id : null;
        }

        public static List<string> Add(List<Job> jobs, string lines, string folder, out int skipped)
        {
            var ids = new HashSet<string>(jobs.Where(j => j.Pending).Select(j => j.Id));
            var invalid = new List<string>();
            skipped = 0;
            foreach (string line in lines.Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0)) {
                string id = VideoId(line);
                if (id == null) invalid.Add(line);
                else if (!ids.Add(id)) skipped++;
                else jobs.Add(new Job { Id = id, Folder = folder, State = Stage.Waiting });
            }
            return invalid;
        }

        public static Job Next(List<Job> jobs, int limit, bool held)
        {
            if (held || jobs.Count(j => j.Busy) >= limit) return null;
            bool probing = jobs.Any(j => j.Busy && j.Probing);
            var available = jobs.Where(j => j.State == Stage.Waiting && !jobs.Any(k => k.Busy && k.Id == j.Id));
            return available.FirstOrDefault(j => !j.Probing) ?? (probing ? null : available.FirstOrDefault());
        }
    }
}
