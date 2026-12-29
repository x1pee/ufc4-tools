using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Ufc4Captions {
public sealed class OverlaySettings {
    public int schema_version = 1;
    public string game_exe = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\games\UFC4\bin\sacredfire-game.exe"));
    public string events_file = "caption-events.jsonl";
    public string index_file = "caption-index.json";
    public int poll_ms = 100;
    public float font_points = 23;
    public float russian_font_points = 18;
    public int caption_y_px = -1;
    public int bottom_margin_px = 110;
    public int width_percent = 86;
    public int max_width_px = 1900;
    public int background_alpha = 196;
    public bool exclude_from_capture = true;
    public string presentation_settings_file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Captions", "visibility-settings.json");
    public void Validate() {
        if (schema_version != 1) throw new InvalidDataException("Unsupported settings schema.");
        if (String.IsNullOrWhiteSpace(game_exe) || !Path.IsPathRooted(game_exe)) throw new InvalidDataException("game_exe must be an absolute path.");
        if (!String.IsNullOrEmpty(presentation_settings_file) && !Path.IsPathRooted(presentation_settings_file)) throw new InvalidDataException("presentation_settings_file must be an absolute path.");
        poll_ms = Math.Max(100, Math.Min(1000, poll_ms));
        font_points = Math.Max(16, Math.Min(40, font_points));
        russian_font_points = Math.Max(14, Math.Min(font_points - 2, russian_font_points));
        bottom_margin_px = Math.Max(0, Math.Min(1000, bottom_margin_px));
        width_percent = Math.Max(40, Math.Min(98, width_percent));
        max_width_px = Math.Max(600, Math.Min(5000, max_width_px));
        background_alpha = Math.Max(0, Math.Min(235, background_alpha));
    }
}
public sealed class CaptionCue { public int start_ms; public int end_ms; public string en; public string ru; }
public sealed class CaptionEntry { public string en; public string ru; public int duration_ms; public string speaker; public CaptionCue[] cues; }
public sealed class CaptionIndex { public int schema_version = 1; public Dictionary<string, CaptionEntry> entries = new Dictionary<string, CaptionEntry>(StringComparer.Ordinal); }
public sealed class CaptionEvent {
    public string type;
    public string event_id;
    public string speech_id;
    public string timestamp_utc;
    public int duration_ms;
    public string speaker;
    public string text_en;
    public string text_ru;
}
public sealed class ActiveCaption {
    public string EventId, SpeechId, English, Russian, Speaker;
    public DateTime StartUtc, EndUtc;
    public int CueIndex = -1;
    public ActiveCaption[] CueFrames;
    public ActiveCaption FrameAt(DateTime now) {
        if (now < StartUtc || now >= EndUtc) return null;
        if (CueFrames == null) return this;
        int low = 0, high = CueFrames.Length - 1;
        while (low <= high) {
            int middle = low + (high - low) / 2; ActiveCaption cue = CueFrames[middle];
            if (now < cue.StartUtc) high = middle - 1;
            else if (now >= cue.EndUtc) low = middle + 1;
            else return cue;
        }
        return null;
    }
}
public sealed class CaptionScheduler {
    public ActiveCaption Timeline { get; private set; }
    public void Apply(CaptionDecision decision) { if (decision.Clear) Timeline = null; else if (decision.Caption != null) Timeline = decision.Caption; }
    public ActiveCaption Current(DateTime now) { if (Timeline != null && now >= Timeline.EndUtc) Timeline = null; return Timeline == null ? null : Timeline.FrameAt(now); }
    public void Clear() { Timeline = null; }
}
public sealed class CaptionDecision {
    public ActiveCaption Caption;
    public bool Clear;
    public string Reason;
}
public static class JsonFiles {
    public static JavaScriptSerializer Serializer(int maxLength) { return new JavaScriptSerializer { MaxJsonLength = maxLength, RecursionLimit = 24 }; }
    public static OverlaySettings Settings(string path) {
        OverlaySettings s = File.Exists(path) ? Serializer(65536).Deserialize<OverlaySettings>(File.ReadAllText(path, Encoding.UTF8)) : new OverlaySettings();
        if (s == null) throw new InvalidDataException("Empty settings."); s.Validate(); return s;
    }
    public static CaptionIndex Index(string path) {
        FileInfo fi = new FileInfo(path); if (!fi.Exists) throw new FileNotFoundException("Caption index missing.", path);
        if (fi.Length > 128L * 1024 * 1024) throw new InvalidDataException("Caption index exceeds 128 MiB.");
        CaptionIndex index = Serializer(128 * 1024 * 1024).Deserialize<CaptionIndex>(File.ReadAllText(path, Encoding.UTF8));
        if (index == null || index.schema_version != 1 || index.entries == null || index.entries.Count > 500000) throw new InvalidDataException("Invalid caption index.");
        return index;
    }
}
public sealed class CaptionResolver {
    readonly CaptionIndex index;
    readonly bool inline;
    readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
    readonly Queue<string> order = new Queue<string>();
    DateTime latest = DateTime.MinValue;
    public CaptionResolver(CaptionIndex value, bool allowInlineForQa) { index = value; inline = allowInlineForQa; }
    public CaptionDecision Resolve(string line, DateTime now) {
        CaptionDecision d = new CaptionDecision();
        CaptionEvent e;
        try { e = JsonFiles.Serializer(32768).Deserialize<CaptionEvent>(line); } catch { d.Reason = "invalid_json"; return d; }
        if (e == null) { d.Reason = "empty_event"; return d; }
        DateTime stamp;
        if (String.IsNullOrEmpty(e.timestamp_utc) || !HasExplicitZone(e.timestamp_utc) || !DateTime.TryParse(e.timestamp_utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out stamp)) { d.Reason = "invalid_timestamp"; return d; }
        stamp = stamp.ToUniversalTime();
        if (stamp > now.AddSeconds(2)) { d.Reason = "future_event"; return d; }
        if (stamp < latest) { d.Reason = "out_of_order"; return d; }
        string eventId = e.event_id;
        if (String.IsNullOrEmpty(eventId)) eventId = (e.type ?? "caption") + "|" + (e.speech_id ?? "") + "|" + e.timestamp_utc;
        if (eventId.Length > 512) { d.Reason = "invalid_event_id"; return d; }
        if (seen.Contains(eventId)) { d.Reason = "duplicate"; return d; }
        if (e.type == "clear") {
            if (stamp < now.AddSeconds(-30)) { d.Reason = "stale_clear"; return d; }
            Remember(eventId); latest = stamp; d.Clear = true; d.Reason = "clear"; return d;
        }
        CaptionEntry entry = null;
        if (!String.IsNullOrEmpty(e.speech_id)) index.entries.TryGetValue(e.speech_id, out entry);
        string en = entry == null ? null : entry.en, ru = entry == null ? null : entry.ru;
        if (inline) { if (!String.IsNullOrWhiteSpace(e.text_en)) en = e.text_en; if (!String.IsNullOrWhiteSpace(e.text_ru)) ru = e.text_ru; }
        bool cueMode = entry != null && entry.cues != null;
        if (!cueMode && (String.IsNullOrWhiteSpace(en) || String.IsNullOrWhiteSpace(ru))) { d.Reason = "missing_bilingual_entry"; return d; }
        int duration = e.duration_ms > 0 ? e.duration_ms : (entry == null ? 0 : entry.duration_ms);
        if (duration <= 0 || duration > 120000) { d.Reason = "invalid_duration"; return d; }
        DateTime end = stamp.AddMilliseconds(duration);
        if (end <= now) { d.Reason = "expired"; return d; }
        if (cueMode) { string invalid = InvalidCues(entry.cues, duration); if (invalid != null) { d.Reason = invalid; return d; } }
        Remember(eventId); latest = stamp;
        d.Caption = new ActiveCaption { EventId = eventId, SpeechId = e.speech_id, English = en == null ? null : Clean(en), Russian = ru == null ? null : Clean(ru), Speaker = e.speaker ?? (entry == null ? null : entry.speaker), StartUtc = stamp, EndUtc = end };
        if (cueMode) {
            d.Caption.CueFrames = new ActiveCaption[entry.cues.Length];
            for (int i = 0; i < entry.cues.Length; i++) { CaptionCue cue = entry.cues[i]; d.Caption.CueFrames[i] = new ActiveCaption { EventId = eventId, SpeechId = e.speech_id, English = cue.en.Trim(), Russian = cue.ru.Trim(), Speaker = d.Caption.Speaker, StartUtc = stamp.AddMilliseconds(cue.start_ms), EndUtc = stamp.AddMilliseconds(cue.end_ms), CueIndex = i }; }
        }
        d.Reason = "caption"; return d;
    }
    public static string InvalidCues(CaptionCue[] cues, int duration) {
        if (cues == null || cues.Length == 0 || cues.Length > 512) return "invalid_cue_count";
        int previous = 0;
        for (int i = 0; i < cues.Length; i++) {
            CaptionCue cue = cues[i];
            if (cue == null || cue.start_ms < 0 || cue.end_ms <= cue.start_ms || cue.end_ms > duration || cue.start_ms < previous) return "invalid_cue_bounds";
            if (cue.end_ms - cue.start_ms > 10000) return "oversized_cue_duration";
            if (String.IsNullOrWhiteSpace(cue.en) || String.IsNullOrWhiteSpace(cue.ru)) return "missing_bilingual_cue";
            if (cue.en.Length > 240 || cue.ru.Length > 320) return "oversized_cue_text";
            previous = cue.end_ms;
        }
        return null;
    }
    static bool HasExplicitZone(string s) { if (s.EndsWith("Z", StringComparison.OrdinalIgnoreCase)) return true; int t = s.IndexOf('T'); return t >= 0 && (s.LastIndexOf('+') > t || s.LastIndexOf('-') > t); }
    static string Clean(string s) { s = s.Replace('\r', ' ').Replace('\t', ' ').Trim(); return s.Length > 1800 ? s.Substring(0, 1797) + "..." : s; }
    void Remember(string key) { seen.Add(key); order.Enqueue(key); while (order.Count > 512) seen.Remove(order.Dequeue()); }
}
public sealed class JsonLineTail {
    public const int MaxLineBytes = 32768, MaxBatchBytes = 262144;
    readonly string path;
    readonly List<byte> pending = new List<byte>();
    readonly byte[] buffer = new byte[8192];
    readonly UTF8Encoding utf8 = new UTF8Encoding(false, true);
    long offset;
    string identity;
    bool skipLine;
    public int OversizeLines { get; private set; }
    public int InvalidUtf8Lines { get; private set; }
    public JsonLineTail(string file) { path = file; }
    public int Drain(Action<string> accept) {
        if (!File.Exists(path)) return 0;
        int count = 0, readTotal = 0;
        Queue<string> recent = new Queue<string>();
        using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, FileOptions.SequentialScan)) {
            string key = Native.FileIdentity(stream.SafeFileHandle);
            if (identity != key || stream.Length < offset) {
                identity = key; pending.Clear(); skipLine = false;
                offset = Math.Max(0, stream.Length - MaxBatchBytes);
                if (offset > 0) { stream.Position = offset - 1; skipLine = stream.ReadByte() != 10; }
            }
            stream.Position = offset;
            while (readTotal < MaxBatchBytes) {
                int n = stream.Read(buffer, 0, Math.Min(buffer.Length, MaxBatchBytes - readTotal)); if (n == 0) break;
                offset += n; readTotal += n;
                for (int i = 0; i < n; i++) {
                    byte b = buffer[i];
                    if (b == 10) {
                        if (!skipLine && pending.Count > 0) {
                            try { string line = utf8.GetString(pending.ToArray()).TrimEnd('\r').TrimStart('\ufeff'); if (line.Length > 0) { recent.Enqueue(line); if (recent.Count > 128) recent.Dequeue(); } }
                            catch (DecoderFallbackException) { InvalidUtf8Lines++; }
                        }
                        pending.Clear(); skipLine = false;
                    } else if (!skipLine) {
                        if (pending.Count >= MaxLineBytes) { pending.Clear(); skipLine = true; OversizeLines++; }
                        else pending.Add(b);
                    }
                }
            }
        }
        while (recent.Count > 0) { accept(recent.Dequeue()); count++; }
        return count;
    }
}
}
