using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Qingzai
{
    // The only supported automatic source is our own, explicitly launched
    // Firefox profile. Never invoke yt-dlp with just a browser name.
    internal static class VerificationBrowser
    {
        private static readonly string Home = Path.Combine(Store.Data, "verification");
        internal static readonly string Profile = Path.Combine(Home, "youtube");
        private static readonly string Marker = Path.Combine(Profile, ".qingzai");
        private static Process browser;

        public static string Executable
        {
            get {
                string folder = Path.Combine(Store.Root, "browser");
                string versionFile = Path.Combine(folder, "version.txt");
                if (File.Exists(versionFile)) {
                    string version = File.ReadAllText(versionFile).Trim();
                    if (Regex.IsMatch(version, @"\A\d+(\.\d+){1,3}\z")) {
                        string path = Path.Combine(folder, version, "core", "firefox.exe");
                        if (File.Exists(path)) return path;
                    }
                }
                foreach (var place in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }) {
                    string folderPath = Environment.GetFolderPath(place);
                    if (String.IsNullOrEmpty(folderPath)) continue;
                    var installed = Path.Combine(folderPath, "Mozilla Firefox", "firefox.exe");
                    if (File.Exists(installed)) return installed;
                }
                return null;
            }
        }

        private static bool Owned
        {
            get {
                return File.Exists(Marker) && (File.GetAttributes(Profile) & FileAttributes.ReparsePoint) == 0;
            }
        }

        public static bool HasProfile
        {
            get { return Owned && File.Exists(Path.Combine(Profile, "cookies.sqlite")); }
        }

        public static bool IsOpen
        {
            get {
                if (browser != null && !browser.HasExited) return true;
                string file = Path.Combine(Profile, "parent.lock");
                if (!File.Exists(file)) return false;
                try {
                    using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                    return false;
                } catch (IOException) { return true; }
                catch (UnauthorizedAccessException) { return true; }
            }
        }

        public static string[] SessionArguments()
        {
            if (IsOpen) throw new IOException("请关闭轻载专用验证窗口，再重试。");
            if (!HasProfile) throw new IOException("专用会话尚未建立，请打开验证窗口。");
            return new[] { "--cookies-from-browser", "firefox:" + Profile };
        }

        internal static ProcessStartInfo StartInfo(string exe)
        {
            if (exe == null) throw new FileNotFoundException("缺少验证组件，请使用含 Firefox 的便携包。");
            if (Directory.Exists(Profile) && !Owned)
                throw new IOException("专用配置目录不属于轻载，请检查 data\\verification。");
            if (!Owned) {
                Directory.CreateDirectory(Profile);
                File.WriteAllText(Marker, "Dedicated verification profile for Qingzai");
                File.WriteAllLines(Path.Combine(Profile, "user.js"), new[] {
                    "user_pref(\"browser.shell.checkDefaultBrowser\", false);",
                    "user_pref(\"browser.startup.page\", 0);",
                    "user_pref(\"browser.startup.homepage\", \"about:blank\");",
                    "user_pref(\"browser.aboutwelcome.enabled\", false);",
                    "user_pref(\"browser.startup.homepage_override.mstone\", \"ignore\");",
                    "user_pref(\"browser.tabs.warnOnClose\", false);",
                    "user_pref(\"signon.rememberSignons\", false);",
                    "user_pref(\"browser.sessionstore.resume_from_crash\", false);",
                    "user_pref(\"browser.migrate.automigrate.enabled\", false);"
                }, new UTF8Encoding(false));
            }
            var psi = new ProcessStartInfo(exe) {
                UseShellExecute = false, WorkingDirectory = Home,
                Arguments = "-wait-for-browser -no-remote --profile " + Runner.Quote(Profile)
            };
            psi.EnvironmentVariables["APPDATA"] = Directory.CreateDirectory(Path.Combine(Home, "roaming")).FullName;
            psi.EnvironmentVariables["LOCALAPPDATA"] = Directory.CreateDirectory(Path.Combine(Home, "local")).FullName;
            return psi;
        }

        public static void Open(Job job)
        {
            if (IsOpen) throw new IOException("请先在已打开的专用窗口完成验证并关闭窗口。");
            var start = StartInfo(Executable);
            string link = job == null ? "https://www.youtube.com/" : job.Link;
            if (job != null && (String.IsNullOrEmpty(job.Id) || QueueRules.VideoId(link) != job.Id))
                throw new IOException("视频链接无效。");
            start.Arguments += " -new-window " + Runner.Quote(link);
            if (browser != null) browser.Dispose();
            browser = Process.Start(start);
        }
    }
}
