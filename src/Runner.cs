using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Qingzai
{
    // A job object owns both the PyInstaller launcher and all its children.
    internal sealed class ProcessGroup : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")]
        static extern bool TerminateJobObject(IntPtr job, uint exitCode);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
        private IntPtr handle;
        public ProcessGroup(Process process)
        {
            handle = CreateJobObject(IntPtr.Zero, null);
            if (handle == IntPtr.Zero || !AssignProcessToJobObject(handle, process.Handle)) {
                Dispose();
                if (!process.HasExited) process.Kill();
                throw new IOException("无法管理下载进程，请检查系统权限。");
            }
        }
        public void Stop() { if (handle != IntPtr.Zero) TerminateJobObject(handle, 1); }
        public void Dispose()
        {
            if (handle != IntPtr.Zero) { Stop(); CloseHandle(handle); handle = IntPtr.Zero; }
        }
    }

    internal class DownloadResult
    {
        public string FilePath, Error;
        public bool Existing;
        public double Size;
        public string Title, Thumbnail, Duration;
        public List<Choice> Choices;
    }

    internal class Report
    {
        public string Title, Thumbnail, Stream, Eta;
        public Stage State;
        public double Total, Received, Speed;
        public bool Estimate;
    }

    internal static class Runner
    {
        // .NET Framework lacks ProcessStartInfo.ArgumentList. Follow the Windows
        // argument quoting rules, including trailing backslashes before a quote.
        public static string Quote(string arg)
        {
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in arg) {
                if (c == '\\') { slashes++; continue; }
                result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                result.Append(c);
                slashes = 0;
            }
            return result.Append('\\', 2 * slashes).Append('"').ToString();
        }

        public static string[] Arguments(Job job)
        {
            var common = new[] {
                "--ignore-config", "--no-plugin-dirs", "--no-cache-dir", "--no-remote-components",
                "--no-playlist", "--encoding", "utf-8", "--extractor-retries", "0",
                "--socket-timeout", "20", "--no-js-runtimes", "--js-runtimes", "deno:" + Path.Combine(Store.Tools, "deno.exe"),
                "--ffmpeg-location", Store.Tools, "--match-filters", "!is_live"
            };
            if (job.Probing) return common.Concat(new[] {
                "--simulate", "--skip-download", "--print", "video:INFO:%(.{title,thumbnail,duration_string})j",
                "--print", Formats.Template
            }).ToArray();
            var selected = job.Selected;
            selected.Validate();
            var args = new List<string>(common) {
                "--windows-filenames", "--no-overwrites", "--continue",
                "--newline", "--progress", "--progress-delta", "0.4", "--no-simulate",
                "-f", selected.Id, "-P", job.Folder, "-o", "%(title).100s [%(id)s] [" + selected.Id + "].%(ext)s",
                "--print", "before_dl:INFO:%(.{title,thumbnail})j",
                "--progress-template", "download:PROGRESS:%(progress.{status,downloaded_bytes,total_bytes,total_bytes_estimate,speed,eta})j:%(info.vcodec)s:%(info.acodec)s",
                "--progress-template", "postprocess:POST:%(progress.postprocessor)s",
                "--print", "after_move:FILE:%(filepath)j"
            };
            if (selected.Id.Contains("+")) {
                args.Add("--merge-output-format");
                args.Add(selected.Container.ToLowerInvariant());
            }
            return args.ToArray();
        }

        private static double Number(Dictionary<string,object> data, string key)
        {
            object value;
            double n;
            return data.TryGetValue(key, out value) && double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n > 0 ? n : 0;
        }
        public static Report ParseProgress(string line)
        {
            int end = line.LastIndexOf('}');
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(line.Substring(9, end - 8));
            var codecs = line.Substring(end + 1).Split(':');
            var r = new Report { State = Stage.Running };
            r.Stream = codecs.Length > 2 && codecs[1] == "none" ? "下载音频" :
                codecs.Length > 2 && codecs[2] == "none" ? "下载视频" : "下载中";
            r.Total = Number(data, "total_bytes");
            if (r.Total == 0) { r.Total = Number(data, "total_bytes_estimate"); r.Estimate = r.Total > 0; }
            r.Received = Number(data, "downloaded_bytes");
            r.Speed = Number(data, "speed");
            double eta = Number(data, "eta");
            if (eta > 0 && eta < 864000) {
                var span = TimeSpan.FromSeconds(eta);
                r.Eta = ((int)span.TotalHours > 0 ? ((int)span.TotalHours).ToString() + ":" : "") + span.ToString(@"mm\:ss");
            }
            return r;
        }

        public static bool NeedsSession(string detail)
        {
            string s = (detail ?? "").ToLowerInvariant();
            return s.Contains("http error 429") || s.Contains("too many requests") || s.Contains("confirm you") ||
                s.Contains("专用会话") || s.Contains("专用验证窗口") || s.Contains("所选会话") ||
                s.Contains("no longer valid") || s.Contains("cookies have been rotated") ||
                s.Contains("cookie 文件有误") || s.Contains("cookie database") || s.Contains("could not find firefox") ||
                s.Contains("sign in") || s.Contains("login required") || s.Contains("not a bot") || s.Contains("captcha");
        }
        public static string Explain(string detail)
        {
            string s = (detail ?? "").ToLowerInvariant();
            if (s.Contains("http error 429") || s.Contains("too many requests"))
                return "YouTube 限流（429），请稍后再试或验证身份。";
            if (s.Contains("no longer valid") || s.Contains("cookies have been rotated"))
                return "YouTube 会话已失效，请在专用窗口中重新验证。";
            if (s.Contains("cookie database") || s.Contains("could not find firefox"))
                return "无法使用专用会话，请确认验证窗口已关闭。";
            if (NeedsSession(s)) return "YouTube 要求验证身份，请点击「处理验证」。";
            if (s.Contains("requested format is not available")) return "所选格式已不可用，请重新解析并选择。";
            if (s.Contains("private video") || s.Contains("unavailable") || s.Contains("removed"))
                return "视频不可用，请确认链接和访问权限。";
            if (s.Contains("no space") || s.Contains("disk full") || s.Contains("磁盘空间"))
                return "磁盘空间不足，请清理空间或更改目录。";
            if (s.Contains("permission") || s.Contains("access is denied") || s.Contains("拒绝访问"))
                return "没有目录写入权限，请更改保存位置。";
            if (s.Contains("timed out") || s.Contains("network") || s.Contains("connect") || s.Contains("http error"))
                return "网络或站点请求失败，请检查连接后重试。";
            if (s.Contains("ffmpeg") || s.Contains("deno") || s.Contains("ffprobe"))
                return "下载组件异常，请检查工具目录。";
            if (s.Contains("live") && s.Contains("filter")) return "暂不支持直播下载。";
            if (s.Contains("no downloadable formats")) return "没有可用的音视频格式，请查看任务详情。";
            return "未生成完整视频，请查看详情。";
        }

        public static DownloadResult Run(Job job, Action<Report> report, CancellationToken token, string sessionFile, bool useProfile = false)
        {
            if (QueueRules.VideoId(job.Link) != job.Id || job.Id == null) throw new IOException("无效的视频 ID。");
            if (useProfile) {
                var args = VerificationBrowser.SessionArguments().Concat(new[] { "--", job.Link }).ToArray();
                return Execute(job, args, report, token);
            }
            using (var session = new LocalSession(sessionFile)) {
                var source = session.Path == null ? new[] { "--", job.Link } :
                    new[] { "--cookies", session.Path, "--", job.Link };
                return Execute(job, source, report, token);
            }
        }

        internal static DownloadResult Execute(Job job, string[] source, Action<Report> report, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!job.Probing) Store.Writable(job.Folder);
            Engines.VerifyLocal(job.Version, false);
            foreach (string name in new[] { "deno.exe", "ffmpeg.exe", "ffprobe.exe" })
                if (!File.Exists(Path.Combine(Store.Tools, name))) throw new FileNotFoundException("缺少依赖 " + name);
            string args = String.Join(" ", Arguments(job).Concat(source).Select(Quote));
            var psi = new ProcessStartInfo(Engines.Exe(job.Version), args) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Store.Root,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            var result = new DownloadResult();
            var errors = new Queue<string>();
            var json = new JavaScriptSerializer();
            bool transferred = false;
            bool processed = false;
            token.ThrowIfCancellationRequested();
            using (var proc = Process.Start(psi))
            using (var group = new ProcessGroup(proc))
            using (token.Register(group.Stop)) {
                // The Windows release writes POST events to stderr even with
                // --print. Serialize callbacks from the two pipe readers.
                Action<string> consume = output => {
                    if (token.IsCancellationRequested) return;
                    if (output.StartsWith("INFO:")) {
                        var data = json.Deserialize<Dictionary<string,string>>(output.Substring(5));
                        data.TryGetValue("title", out result.Title);
                        data.TryGetValue("thumbnail", out result.Thumbnail);
                        data.TryGetValue("duration_string", out result.Duration);
                        report(new Report { State = Stage.Parsing, Title = result.Title, Thumbnail = result.Thumbnail });
                    } else if (job.Probing && output.StartsWith("FORMATS:")) {
                        result.Choices = Formats.Read(output.Substring(8));
                    } else if (output.StartsWith("PROGRESS:")) {
                        try {
                            var update = ParseProgress(output);
                            if (output.Contains("downloading")) transferred = true;
                            if (!processed) report(update);
                        } catch (ArgumentException) { /* Future versions may omit a progress field. */ }
                    } else if (output.StartsWith("POST:")) {
                        if (!processed && (output.Contains("Merger") || output.Contains("Fixup"))) {
                            processed = true;
                            report(new Report { State = Stage.Merging });
                        }
                    } else if (output.StartsWith("FILE:")) result.FilePath = json.Deserialize<string>(output.Substring(5));
                    else {
                        if (errors.Count > 10) errors.Dequeue();
                        string safe = Regex.Replace(output, @"https?://[^\s]+", "[网址]");
                        if (Regex.IsMatch(safe, @"(?i)(invalid cookie|skipping cookie|cookie.*line|cookie.*load|cookies-.*\.txt|\t)"))
                            safe = "Cookie 文件有误，请检查 Netscape 格式。";
                        errors.Enqueue(safe.Length > 700 ? safe.Substring(0, 700) : safe);
                    }
                };
                Action<StreamReader> drain = reader => {
                    string line;
                    while ((line = reader.ReadLine()) != null) {
                        lock (errors) consume(line);
                    }
                };
                var errTask = Task.Run(() => drain(proc.StandardError));
                drain(proc.StandardOutput);
                proc.WaitForExit();
                errTask.GetAwaiter().GetResult();
                token.ThrowIfCancellationRequested();
                if (job.Probing) {
                    if (proc.ExitCode != 0 || result.Choices == null || result.Choices.Count == 0)
                        result.Error = "yt-dlp 解析失败（退出码 " + proc.ExitCode + "）。No downloadable formats.\n" + String.Join("\n", errors);
                    return result;
                }
                var file = String.IsNullOrEmpty(result.FilePath) ? null : new FileInfo(result.FilePath);
                if (proc.ExitCode != 0 || file == null || !file.Exists || file.Length == 0 ||
                    file.Extension.Equals(".part", StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(file.Directory.FullName.TrimEnd('\\'), Path.GetFullPath(job.Folder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) {
                    result.Error = "yt-dlp 退出码 " + proc.ExitCode + "。未确认成品文件。\n" + String.Join("\n", errors);
                } else {
                    result.Size = file.Length;
                    result.Existing = !transferred && !processed;
                }
            }
            return result;
        }
    }
}
