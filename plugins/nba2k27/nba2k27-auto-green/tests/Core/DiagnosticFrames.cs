using System.Diagnostics;
using System.Text.Json;

// Device-free tools only. Studio itself records and plays clips without FFmpeg.
// A yielded frame (including its reusable pixel buffer) is valid until the next MoveNext.
internal static class DiagnosticFrames
{
    internal static IEnumerable<(JsonElement Entry, string? Clip, byte[]? Bgra)> Read(
        string directory, JsonElement manifest, bool decode = false)
    {
        if (!manifest.TryGetProperty("clips", out var clips))
        {
            // A long recording keeps its earlier frames in numbered files beside the report.
            int number = 0;
            if (manifest.TryGetProperty("earlierFrames", out var parts))
                foreach (var part in parts.EnumerateArray())
                {
                    string name = $"frames-{++number:D4}.json";
                    if (part.GetProperty("file").GetString() != name) throw new InvalidDataException("Invalid diagnostic frame file name.");
                    using var earlier = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, name)));
                    var rows = earlier.RootElement.GetProperty("frames");
                    if (rows.GetArrayLength() != part.GetProperty("count").GetInt32()) throw new InvalidDataException($"Incomplete {name}.");
                    foreach (var frame in rows.EnumerateArray()) yield return (frame, null, null);
                }
            foreach (var frame in manifest.GetProperty("frames").EnumerateArray()) yield return (frame, null, null);
            yield break;
        }
        if (manifest.GetProperty("version").GetInt32() != 2) throw new InvalidDataException("Unsupported clip format.");
        byte[] pixels = [];
        var seen = new HashSet<(long Generation, long Sequence)>();
        foreach (var shot in clips.EnumerateArray().OrderBy(c => c.GetProperty("pressTicks").GetInt64()))
        {
            string stem = $"shot-{shot.GetProperty("number").GetInt32():D5}";
            string? video = shot.GetProperty("video").GetString();
            if (shot.GetProperty("report").GetString() != stem + ".json" || (video is not null && video != stem + ".mp4"))
                throw new InvalidDataException("Invalid diagnostic clip name.");
            using var report = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, stem + ".json")));
            using var decoder = decode && video is not null ? OpenVideo(Path.GetFullPath(Path.Combine(directory, video)), shot, report.RootElement) : null;
            try
            {
                foreach (var frame in report.RootElement.GetProperty("frames").EnumerateArray())
                {
                    bool encoded = frame.GetProperty("imageStatus").GetString() == "encoded";
                    byte[]? decoded = null;
                    if (encoded && decode)
                    {
                        if (decoder is null) throw new InvalidDataException("Missing shot video.");
                        int width = frame.GetProperty("width").GetInt32(), height = frame.GetProperty("height").GetInt32();
                        if (width is <= 0 or > 8192 || height is <= 0 or > 8192 || frame.GetProperty("stride").GetInt32() != width * 4)
                            throw new InvalidDataException("Invalid shot video dimensions.");
                        int length = checked(width * height * 4);
                        if (pixels.Length != length) pixels = new byte[length];
                        decoder.StandardOutput.BaseStream.ReadExactly(pixels);
                        decoded = pixels;
                    }
                    // Decode the overlapping prefix to maintain position in this MP4, then skip it.
                    if (seen.Add((frame.GetProperty("sourceGeneration").GetInt64(), frame.GetProperty("sequence").GetInt64())))
                        yield return (frame, encoded ? video : null, decoded);
                }
                if (decoder is not null && (decoder.StandardOutput.BaseStream.ReadByte() != -1 ||
                    !decoder.WaitForExit(10000) || decoder.ExitCode != 0))
                    throw new InvalidDataException($"Decoded video did not match {stem}.json.");
            }
            finally { if (decoder is { HasExited: false }) decoder.Kill(); }
        }
    }

    // Some recordings include video pre-roll and unprocessed frames between samples.
    // Align by presentation time before pairing pixels with the original controller polls.
    private static string FrameFilter(string path, JsonElement shot, JsonElement report)
    {
        var frames = report.GetProperty("frames").EnumerateArray()
            .Where(f => f.GetProperty("imageStatus").GetString() == "encoded").ToArray();
        if (frames.Length == shot.GetProperty("videoFrames").GetInt32()) return "null";
        long start = report.GetProperty("videoStartTicks").GetInt64();
        double frequency = report.GetProperty("stopwatchFrequency").GetInt64();
        using var probe = Process.Start(new ProcessStartInfo("ffprobe")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            ArgumentList = { "-v", "error", "-protocol_whitelist", "file", "-f", "mov", "-select_streams", "v:0",
                "-show_entries", "packet=pts_time", "-of", "csv=p=0", path }
        }) ?? throw new IOException("Install ffprobe to match recorded video timestamps.");
        var pts = probe.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).Order().ToArray();
        if (!probe.WaitForExit(10000) || probe.ExitCode != 0) throw new InvalidDataException("Video timestamp probe failed.");
        var ranges = new List<string>();
        int next = 0, first = -1, last = -1;
        foreach (var frame in frames)
        {
            double time = (frame.GetProperty("captureTicks").GetInt64() - start) / frequency;
            while (next < pts.Length && pts[next] < time - .0001) next++;
            if (next == pts.Length || Math.Abs(pts[next] - time) > .0001)
                throw new InvalidDataException($"No video frame at {time:F6}s in {path}.");
            if (first < 0 || next > last + 1)
            {
                if (first >= 0) ranges.Add($"between(n,{first},{last})");
                first = next;
            }
            last = next++;
        }
        if (first < 0) return "select=0";
        ranges.Add($"between(n,{first},{last})");
        return "select='" + string.Join("+", ranges) + "'";
    }

    private static Process OpenVideo(string path, JsonElement shot, JsonElement report)
    {
        var options = new ProcessStartInfo("ffmpeg")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
            ArgumentList = { "-nostdin", "-v", "error", "-xerror", "-protocol_whitelist", "file", "-f", "mov",
                "-i", path, "-map", "0:v:0", "-vf", FrameFilter(path, shot, report), "-fps_mode", "passthrough", "-enc_time_base", "1:1000000",
                "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" }
        };
        return Process.Start(options) ?? throw new IOException("Install FFmpeg to replay compressed diagnostic pixels.");
    }
}
