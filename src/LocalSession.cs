using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Qingzai
{
    // Only an explicitly selected Netscape file is accepted. yt-dlp writes
    // cookies on exit, so never point it at the user's original file.
    internal sealed class LocalSession : IDisposable
    {
        public string Path { get; private set; }

        public static List<string> ReadYouTube(string source)
        {
            if (!File.Exists(source) || new FileInfo(source).Length > 4194304)
                throw new IOException("请重新选择有效的 YouTube cookies.txt 文件（最大 4 MB）。");
            var result = new List<string> { "# Netscape HTTP Cookie File" };
            foreach (var line in File.ReadLines(source, Encoding.UTF8)) {
                var clean = line.StartsWith("#HttpOnly_", StringComparison.Ordinal) ? line.Substring(10) : line;
                if (String.IsNullOrWhiteSpace(clean) || clean.StartsWith("#")) continue;
                var row = clean.Split('\t');
                long expiry;
                if (row.Length != 7 || !Int64.TryParse(row[4], out expiry)) continue;
                string host = row[0].TrimStart('.').ToLowerInvariant();
                if (host != "youtube.com" && !host.EndsWith(".youtube.com", StringComparison.Ordinal)) continue;
                if (expiry > 0 && expiry < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) continue;
                if ((row[1] != "TRUE" && row[1] != "FALSE") || (row[3] != "TRUE" && row[3] != "FALSE") ||
                    !row[2].StartsWith("/") || row[5].Length == 0 || row[6].Length == 0) continue;
                result.Add(line);
            }
            if (result.Count == 1) throw new InvalidDataException("未找到有效的 youtube.com 条目，请使用未过期的 Netscape 格式文件。");
            return result;
        }

        public LocalSession(string source)
        {
            if (String.IsNullOrEmpty(source)) return;
            List<string> lines;
            try { lines = ReadYouTube(source); }
            catch (Exception) { throw new IOException("无法读取所选会话，请在访问设置中重新选择有效的 cookies.txt。"); }
            Path = System.IO.Path.Combine(Store.Temp, "cookies-" + Guid.NewGuid().ToString("N") + ".txt");
            try { File.WriteAllLines(Path, lines, new UTF8Encoding(false)); }
            catch { Dispose(); throw; }
        }
        public void Dispose()
        {
            if (Path != null && File.Exists(Path)) File.Delete(Path);
            Path = null;
        }

        public static void ClearInterrupted()
        {
            // Called only after acquiring the application lock.
            foreach (string file in Directory.GetFiles(Store.Temp, "cookies-*.txt")) {
                Guid id;
                if (Guid.TryParseExact(System.IO.Path.GetFileNameWithoutExtension(file).Substring(8), "N", out id))
                    File.Delete(file);
            }
        }
    }
}
