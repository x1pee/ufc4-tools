using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;

namespace Ufc4Captions {
public sealed class CaptionPresentationPosition {
    public readonly int XPercent, BottomPercent;
    public CaptionPresentationPosition(int x, int bottom) { XPercent = x; BottomPercent = bottom; }
}
public sealed class CaptionPresentationProfile {
    public readonly int TextOpacity, BackgroundOpacity;
    public CaptionPresentationProfile(int text, int background) { TextOpacity = text; BackgroundOpacity = background; }
    public static int Alpha(int original, int percent) { return (int)Math.Round(original * percent / 100.0, MidpointRounding.AwayFromZero); }
}
public sealed class CaptionPresentationSpec {
    public readonly CaptionPresentationPosition Position;
    public readonly CaptionPresentationProfile OutsideFight, InFight;
    public bool OutsideOnly = true;
    public CaptionPresentationSpec(CaptionPresentationPosition position, CaptionPresentationProfile outside, CaptionPresentationProfile inside) { Position = position; OutsideFight = outside; InFight = inside; }
    public static CaptionPresentationSpec Defaults() { return new CaptionPresentationSpec(new CaptionPresentationPosition(50, 6), new CaptionPresentationProfile(100, 70), new CaptionPresentationProfile(60, 30)); }
    public bool Same(CaptionPresentationSpec other) { return other != null && OutsideOnly == other.OutsideOnly && Position.XPercent == other.Position.XPercent && Position.BottomPercent == other.Position.BottomPercent && OutsideFight.TextOpacity == other.OutsideFight.TextOpacity && OutsideFight.BackgroundOpacity == other.OutsideFight.BackgroundOpacity && InFight.TextOpacity == other.InFight.TextOpacity && InFight.BackgroundOpacity == other.InFight.BackgroundOpacity; }
    public static Rectangle Place(Rectangle monitor, Size bitmap, CaptionPresentationPosition position) {
        int availableX = Math.Max(0, monitor.Width - bitmap.Width), availableY = Math.Max(0, monitor.Height - bitmap.Height);
        int x = monitor.Left + (int)Math.Round(availableX * position.XPercent / 100.0, MidpointRounding.AwayFromZero);
        int bottom = (int)Math.Round(availableY * position.BottomPercent / 100.0, MidpointRounding.AwayFromZero);
        return new Rectangle(x, monitor.Top + availableY - bottom, bitmap.Width, bitmap.Height);
    }
}
public sealed class CaptionPresentationStore {
    public const int MaxBytes = 8192;
    readonly string path;
    double nextPoll = Double.NegativeInfinity;
    string metadata;
    public CaptionPresentationSpec Current { get; private set; }
    public int ContentReads { get; private set; }
    public int MetadataReads { get; private set; }
    public string Error { get; private set; }
    public CaptionPresentationStore(string file) { path = file; Current = CaptionPresentationSpec.Defaults(); }
    public static double MonotonicSeconds() { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; }
    static Dictionary<string, object> Object(object value) { return value as Dictionary<string, object>; }
    static object Field(Dictionary<string, object> value, string key) { object result; return value != null && value.TryGetValue(key, out result) ? result : null; }
    static bool Version(object value) { return value is int && (int)value == 1; }
    static int Number(object value, int fallback) {
        if (!(value is int || value is long || value is decimal || value is double || value is float)) return fallback;
        double number;
        try { number = Convert.ToDouble(value, CultureInfo.InvariantCulture); } catch (Exception) { return fallback; }
        if (Double.IsNaN(number) || Double.IsInfinity(number)) return fallback;
        return (int)Math.Truncate(Math.Max(0, Math.Min(100, number)));
    }
    public static CaptionPresentationSpec Parse(string json) {
        Dictionary<string, object> root = Object(JsonFiles.Serializer(MaxBytes).DeserializeObject(json));
        if (root == null || !Version(Field(root, "schema_version"))) throw new InvalidDataException("Unsupported visibility settings schema.");
        object raw;
        if (!root.TryGetValue("presentation", out raw)) return CaptionPresentationSpec.Defaults();
        Dictionary<string, object> value = Object(raw);
        if (value == null || !Version(Field(value, "schema_version"))) throw new InvalidDataException("Unsupported presentation schema.");
        Dictionary<string, object> position = Object(Field(value, "position")), outside = Object(Field(value, "outside_fight")), inside = Object(Field(value, "in_fight"));
        return new CaptionPresentationSpec(new CaptionPresentationPosition(Number(Field(position, "x_percent"), 50), Number(Field(position, "bottom_percent"), 6)), new CaptionPresentationProfile(Number(Field(outside, "text_opacity"), 100), Number(Field(outside, "background_opacity"), 70)), new CaptionPresentationProfile(Number(Field(inside, "text_opacity"), 60), Number(Field(inside, "background_opacity"), 30)));
    }
    static string Metadata(FileInfo file) { return file.Length.ToString(CultureInfo.InvariantCulture) + ":" + file.LastWriteTimeUtc.Ticks + ":" + file.CreationTimeUtc.Ticks; }
    public bool Poll(double now) {
        if (now < nextPoll) return false;
        nextPoll = now + .1;
        if (String.IsNullOrEmpty(path)) return false;
        try {
            MetadataReads++;
            FileInfo before = new FileInfo(path);
            if (!before.Exists || before.Length > MaxBytes) throw new InvalidDataException("Presentation settings missing or exceed 8 KiB.");
            string stamp = Metadata(before);
            if (stamp == metadata) return false;
            metadata = stamp;
            string raw;
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                if (stream.Length > MaxBytes) throw new InvalidDataException("Presentation settings exceed 8 KiB.");
                byte[] bytes = new byte[MaxBytes + 1]; int used = 0, count;
                while (used < bytes.Length && (count = stream.Read(bytes, used, bytes.Length - used)) > 0) used += count;
                if (used > MaxBytes) throw new InvalidDataException("Presentation settings exceed 8 KiB.");
                ContentReads++; raw = new UTF8Encoding(false, true).GetString(bytes, 0, used).TrimStart('\ufeff');
            }
            FileInfo after = new FileInfo(path);
            if (!after.Exists || Metadata(after) != stamp) { metadata = null; throw new IOException("Presentation settings changed while reading."); }
            CaptionPresentationSpec candidate = Parse(raw);
            var settings = Object(JsonFiles.Serializer(MaxBytes).DeserializeObject(raw));
            candidate.OutsideOnly = !String.Equals(Field(settings, "mode") as string, "always", StringComparison.Ordinal);
            Error = null;
            if (Current.Same(candidate)) return false;
            Current = candidate; return true;
        } catch (Exception error) {
            if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is ArgumentException || error is InvalidOperationException)) throw;
            if (!(error is InvalidDataException || error is ArgumentException || error is InvalidOperationException)) metadata = null;
            Error = error.GetType().Name; return false;
        }
    }
}
public sealed class CaptionPresentationContext {
    public string Profile { get; private set; }
    public int Revision { get; private set; }
    public CaptionPresentationContext() { Profile = "in_fight"; }
    public bool Apply(string line) {
        if (line.IndexOf("\"presentation_context\"", StringComparison.Ordinal) < 0) return false;
        string profile = "in_fight";
        try {
            Dictionary<string, object> value = JsonFiles.Serializer(CaptionPresentationStore.MaxBytes).DeserializeObject(line) as Dictionary<string, object>;
            object kind, schema, name;
            if (value == null || !value.TryGetValue("type", out kind) || !String.Equals(kind as string, "presentation_context", StringComparison.Ordinal)) return false;
            if (value.TryGetValue("schema_version", out schema) && schema is int && (int)schema == 1 && value.TryGetValue("profile", out name) && (String.Equals(name as string, "outside_fight", StringComparison.Ordinal) || String.Equals(name as string, "in_fight", StringComparison.Ordinal))) profile = (string)name;
        } catch (ArgumentException) { }
        if (profile != Profile) { Profile = profile; Revision++; }
        return true;
    }
    public CaptionPresentationProfile Select(CaptionPresentationSpec spec) { return Profile == "outside_fight" ? spec.OutsideFight : spec.InFight; }
}
}
