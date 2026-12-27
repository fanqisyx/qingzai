using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Qingzai
{
    // Save only small, displayable format descriptors. Media URLs and
    // extractor headers can expire and must never go into the queue file.
    public class Choice
    {
        public string Id { get; set; }
        public string Container { get; set; }
        public string Quality { get; set; }
        public string Encoding { get; set; }
        public string Size { get; set; }
        public bool Audio { get; set; }
        [ScriptIgnore] public string Label {
            get { return (Audio ? "仅音频 · " : "") + Quality + " · " + Container + " · " + Encoding; }
        }
        public void Validate()
        {
            if (!Regex.IsMatch(Id ?? "", @"\A[a-zA-Z0-9_-]{1,64}(\+[a-zA-Z0-9_-]{1,64})?\z") ||
                !Regex.IsMatch(Container ?? "", @"\A(MP4|WEBM|MKV|M4A|OGG|OPUS|MP3|AAC|MOV|FLAC|WAV|3GP)\z"))
                throw new InvalidOperationException("格式信息无效，请重新解析。");
        }
    }

    internal class Track
    {
        public string format_id { get; set; }
        public string ext { get; set; }
        public string vcodec { get; set; }
        public string acodec { get; set; }
        public string language { get; set; }
        public double? height { get; set; }
        public double? fps { get; set; }
        public double? abr { get; set; }
        public double? tbr { get; set; }
        public double? filesize { get; set; }
        public double? filesize_approx { get; set; }
        public object has_drm { get; set; }

        public bool Audio { get { return !String.IsNullOrEmpty(acodec) && acodec != "none"; } }
        public bool Video { get { return !String.IsNullOrEmpty(vcodec) && vcodec != "none" && height > 0; } }
        public double Bytes { get { return filesize ?? filesize_approx ?? 0; } }
    }

    internal static class Formats
    {
        public const string Template = "video:FORMATS:%(formats.:.{format_id,ext,vcodec,acodec,height,fps,abr,tbr,filesize,filesize_approx,language,has_drm})j";
        private static string Codec(string name)
        {
            string c = name.Split('.')[0].ToLowerInvariant();
            switch (c) {
                case "avc1": return "H.264";
                case "hev1": case "hvc1": return "H.265";
                case "av01": return "AV1";
                case "vp09": return "VP9";
                case "mp4a": return "AAC";
                default: return c.ToUpperInvariant();
            }
        }

        private static bool Compatible(Track video, Track audio)
        {
            if (video.ext == "mp4") return audio.ext == "m4a" || audio.ext == "mp4";
            if (video.ext == "webm") return audio.ext == "webm" || audio.ext == "opus";
            return video.ext == "mkv";
        }
        private static Choice Make(Track track, Track extra)
        {
            var choice = new Choice {
                Audio = !track.Video, Id = track.format_id, Container = track.ext.ToUpperInvariant()
            };
            var audio = extra ?? track;
            if (extra != null) {
                choice.Id += "+" + extra.format_id;
                if (!Compatible(track, extra)) choice.Container = "MKV";
            }
            if (track.Video) {
                choice.Quality = track.height.Value.ToString("0") + "p";
                if (track.fps > 0) choice.Quality += "  " + track.fps.Value.ToString("0.#") + " fps";
                choice.Encoding = Codec(track.vcodec) + " + " + Codec(audio.acodec);
            } else {
                var rate = track.abr ?? track.tbr ?? 0;
                choice.Quality = rate > 0 ? rate.ToString("0.#") + " kbps" : "原始音轨";
                choice.Encoding = Codec(track.acodec);
            }
            if (!String.IsNullOrEmpty(audio.language)) choice.Encoding += "  " + audio.language;
            choice.Size = "大小未知";
            if (track.Bytes > 0 && (extra == null || extra.Bytes > 0)) {
                bool approx = !track.filesize.HasValue || extra != null;
                choice.Size = (approx ? "约 " : "") + Job.Bytes(track.Bytes + (extra == null ? 0 : extra.Bytes));
            }
            choice.Validate();
            return choice;
        }

        public static List<Choice> Read(string json)
        {
            var source = new JavaScriptSerializer().Deserialize<List<Track>>(json) ?? new List<Track>();
            var valid = source.Where(f => f != null && (f.has_drm == null || Object.Equals(f.has_drm, false)) &&
                Regex.IsMatch(f.format_id ?? "", @"\A[a-zA-Z0-9_-]{1,64}\z") &&
                Regex.IsMatch(f.ext ?? "", @"\A(mp4|webm|mkv|m4a|ogg|opus|mp3|aac|mov|flac|wav|3gp)\z")).ToList();
            // yt-dlp orders formats from least to most preferred. Pick the best
            // matching audio track for a video-only stream, never a silent result.
            valid.Reverse();
            var audio = valid.Where(x => x.vcodec == "none" && x.Audio).ToList();
            var result = new List<Choice>();
            foreach (var v in valid.Where(x => x.Video).OrderByDescending(x => x.height).ThenByDescending(x => x.fps)) {
                var extra = v.Audio ? null : audio.FirstOrDefault(a => Compatible(v,a)) ?? audio.FirstOrDefault();
                if (v.Audio || extra != null) result.Add(Make(v, extra));
            }
            result.AddRange(audio.OrderByDescending(x => x.abr ?? x.tbr).Select(x => Make(x, null)));
            return result.GroupBy(x => x.Id).Select(g => g.First()).ToList();
        }
    }
}
