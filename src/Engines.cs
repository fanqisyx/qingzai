using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Qingzai
{
    internal class Selection
    {
        public string Current { get; set; }
        public string Previous { get; set; }
    }

    internal class Asset
    {
        public string name { get; set; }
        public string digest { get; set; }
        public string browser_download_url { get; set; }
        public long size { get; set; }
    }

    internal class Release
    {
        public string tag_name { get; set; }
        public bool draft { get; set; }
        public bool prerelease { get; set; }
        public Asset[] assets { get; set; }
    }

    internal class Engines
    {
        private const string Latest = "https://api.github.com/repos/yt-dlp/yt-dlp/releases/latest";
        private static readonly HttpClient Http = CreateClient();
        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Qingzai-Windows/0.1");
            return client;
        }

        public static readonly string Home = Path.Combine(Store.Root, "engines");
        public Selection Active { get; private set; }
        public string Bundled { get; private set; }
        public Engines()
        {
            Bundled = File.ReadAllText(Path.Combine(Store.Root, "bundled.txt")).Trim();
            Validate(Bundled);
            Active = Store.Read<Selection>("engine.json");
            if (String.IsNullOrWhiteSpace(Active.Current)) Active.Current = Bundled;
            Validate(Active.Current);
            if (!String.IsNullOrEmpty(Active.Previous)) Validate(Active.Previous);
        }

        public static void Validate(string tag)
        {
            if (!Regex.IsMatch(tag ?? "", @"\A[0-9]{4}\.[0-9]{2}\.[0-9]{2}(\.[0-9]{1,6})?\z"))
                throw new InvalidDataException("无法识别引擎版本。");
        }
        public static string Exe(string tag)
        {
            Validate(tag);
            return Path.Combine(Home, tag, "yt-dlp.exe");
        }
        public static int Compare(string a, string b)
        {
            Validate(a); Validate(b);
            return new Version(a).CompareTo(new Version(b));
        }
        private static string Hash(string path)
        {
            using (var sha = SHA256.Create())
            using (var input = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
        }
        public static void Verify(string exe, string tag, string expected, bool run)
        {
            Validate(tag);
            if (!Regex.IsMatch(expected, @"\A[a-fA-F0-9]{64}\z") || !Hash(exe).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("yt-dlp.exe 的 SHA-256 校验失败。");
            if (!run) return;
            var start = new ProcessStartInfo(exe, "--ignore-config --no-plugin-dirs --version") {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
                WorkingDirectory = Path.GetDirectoryName(exe)
            };
            using (var proc = Process.Start(start)) {
                if (!proc.WaitForExit(20000)) { proc.Kill(); throw new IOException("引擎验证超时。"); }
                if (proc.ExitCode != 0 || proc.StandardOutput.ReadToEnd().Trim() != tag)
                    throw new InvalidDataException("引擎返回的版本与发布记录不符。");
            }
        }
        public static void VerifyLocal(string tag, bool run)
        {
            var exe = Exe(tag);
            Verify(exe, tag, File.ReadAllText(Path.Combine(Home, tag, "sha256.txt")).Trim(), run);
        }
        public static async Task<Release> Check()
        {
            var json = await Http.GetStringAsync(Latest).ConfigureAwait(false);
            var release = new JavaScriptSerializer().Deserialize<Release>(json);
            if (release == null || release.draft || release.prerelease || release.assets == null)
                throw new InvalidDataException("未找到稳定版本。");
            Validate(release.tag_name);
            return release;
        }
        private static Asset GetAsset(Release r, string name)
        {
            var asset = r.assets.SingleOrDefault(x => x.name == name);
            string expected = "https://github.com/yt-dlp/yt-dlp/releases/download/" + r.tag_name + "/" + name;
            if (asset == null || asset.browser_download_url != expected)
                throw new InvalidDataException("缺少官方发布文件 " + name);
            return asset;
        }
        public static async Task<string> Expected(Release r)
        {
            var asset = GetAsset(r, "yt-dlp.exe");
            if (Regex.IsMatch(asset.digest ?? "", @"^sha256:[a-fA-F0-9]{64}$")) return asset.digest.Substring(7);
            var list = await Http.GetStringAsync(GetAsset(r, "SHA2-256SUMS").browser_download_url).ConfigureAwait(false);
            var m = Regex.Match(list, @"(?m)^([A-Fa-f0-9]{64})[ \t]+\*?yt-dlp\.exe\r?$");
            if (!m.Success) throw new InvalidDataException("没有找到 SHA-256 摘要。");
            return m.Groups[1].Value;
        }

        // Install side by side. Never replace the executable a running task has opened.
        public async Task Install(Release release, IProgress<string> progress)
        {
            string tag = release.tag_name;
            Validate(tag);
            if (Compare(tag, Active.Current) <= 0) throw new InvalidOperationException("没有更高的稳定版本。");
            var asset = GetAsset(release, "yt-dlp.exe");
            string digest = await Expected(release).ConfigureAwait(false);
            string dest = Exe(tag);
            if (File.Exists(dest)) {
                Verify(dest, tag, digest, true);
                VerifyLocal(tag, false);
            } else {
                string temp = Path.Combine(Store.Temp, "engine-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);
                string file = Path.Combine(temp, "yt-dlp.exe");
                string hashFile = Path.Combine(temp, "sha256.txt");
                try {
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                    using (var response = await Http.GetAsync(asset.browser_download_url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false)) {
                        response.EnsureSuccessStatusCode();
                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var output = File.Create(file)) {
                            var buffer = new byte[65536];
                            int n, last = -1;
                            long count = 0;
                            while ((n = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0) {
                                output.Write(buffer, 0, n);
                                count += n;
                                if (count > asset.size || asset.size > 268435456) throw new InvalidDataException("下载大小异常。");
                                int percent = (int)(100 * count / asset.size);
                                if (percent != last) { progress.Report("正在下载 yt-dlp " + tag + "    " + percent + "%"); last = percent; }
                            }
                            if (count != asset.size) throw new InvalidDataException("下载不完整，请重试。");
                        }
                    }
                    progress.Report("正在校验文件并验证版本…");
                    Verify(file, tag, digest, true);
                    File.WriteAllText(hashFile, digest);
                    Directory.Move(temp, Path.GetDirectoryName(dest));
                } finally {
                    if (File.Exists(file)) File.Delete(file);
                    if (File.Exists(hashFile)) File.Delete(hashFile);
                    if (Directory.Exists(temp)) Directory.Delete(temp);
                }
            }
            Activate(tag);
        }
        public void Rollback()
        {
            string previous = Active.Previous;
            VerifyLocal(previous, true);
            Activate(previous);
        }
        private void Activate(string tag)
        {
            var next = new Selection { Current = tag, Previous = Active.Current };
            Store.Write("engine.json", next);
            Active = next;
        }
    }
}
