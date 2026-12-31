using System.Text.Json;
using AccessRelayStudio.Core;
using AccessRelayStudio.RemotePlay;
using AccessRelayStudio.Vision;
using static AccessRelayStudio.RemotePlay.GStreamerNative;

// Exercise the production D3D12 NV12 surface. Keep each GPU sample alive until
// the synchronous native observer has finished all lazy reads and band dispatches.
internal sealed class NativeGpuReplay : IVisionTileFrame, IVisionBandFrame, IDisposable
{
    private readonly string _root;
    private readonly bool _managed;
    private long _reads;
    private string? _clip;
    private nint _pipe, _sink, _sample;
    private long _origin, _hz;
    private int _frames, _tiles, _batches, _accepted, _curves;
    private ICapturedFrameSurface? _surface;
    private IVisionTileFrame Shared => (IVisionTileFrame)_surface!;
    private IVisionBandFrame Bands => (IVisionBandFrame)_surface!;
    public byte[] PixelStorage => Shared.PixelStorage;
    public byte[] TileStates => Shared.TileStates;
    public ReadOnlySpan<uint> Mask => Shared.Mask;
    public void EnsureTile(int index) { _tiles++; Shared.EnsureTile(index); }
    public void QueueRegion(int left, int top, int right, int bottom) => Shared.QueueRegion(left, top, right, bottom);
    public uint ReadPixel(int index)
    {
        if (!_managed) throw new InvalidOperationException("Unexpected per-pixel managed callback.");
        _reads++;
        return Shared.ReadPixel(index);
    }

    public bool TryMeasureBands(ReadOnlySpan<VisionBand> bands, ReadOnlySpan<float> rows, VisionBandFilter filter,
        VisionBandContrast? contrast, VisionBandFill? fill, Span<VisionBandResult> result)
    {
        _batches++; _curves += bands.Length;
        bool ok = Bands.TryMeasureBands(bands, rows, filter, contrast, fill, result);
        if (ok) _accepted++;
        return ok;
    }

    public bool TryMeasureBandEdges(ReadOnlySpan<VisionBand> bands, float wall, float outside, float luma,
        float chroma, VisionBandFill? fill, Span<VisionBandResult> result)
    {
        _batches++; _curves += bands.Length;
        bool ok = Bands.TryMeasureBandEdges(bands, wall, outside, luma, chroma, fill, result);
        if (ok) _accepted++;
        return ok;
    }

    internal NativeGpuReplay(string root, bool managed)
    {
        _managed = managed;
        _root = Path.GetFullPath(root);
        GStreamerNative.Initialize();
        // Match the live session's capability probe. It compiles the scoring shader
        // before a shot can start, outside the predictor's per-frame timings.
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        _ = XboxObservationConversion.Select(false, Console.WriteLine, out bool gpu, out string caps);
        if (!gpu || caps != XboxObservationConversion.Nv12TextureCaps)
            throw new InvalidOperationException("Direct D3D12 NV12 classification unavailable.");
        Console.WriteLine($"Studio GPU startup probe took {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} ms.");
    }

    private void Open(string clip, int w, int h)
    {
        Close();
        if (Path.GetFileName(clip) != clip || Path.GetExtension(clip) != ".mp4" ||
            w is <= 0 or > 8192 || h is <= 0 or > 8192) throw new InvalidDataException("Invalid clip.");
        var path = Path.Combine(_root, clip);
        using var report = JsonDocument.Parse(File.ReadAllBytes(Path.ChangeExtension(path, ".json")));
        _origin = report.RootElement.GetProperty("videoStartTicks").GetInt64();
        _hz = report.RootElement.GetProperty("stopwatchFrequency").GetInt64();
        string location = "\"" + path.Replace('\\', '/').Replace("\"", "\\\"") + "\"";
        _pipe = XboxColorConversionBenchmark.Parse($"filesrc location={location} ! qtdemux ! h264parse ! d3d12h264dec ! " +
            $"video/x-raw(memory:D3D12Memory),format=NV12,width={w},height={h} ! appsink name=frames max-buffers=2 drop=false sync=false async=false");
        _sink = gst_bin_get_by_name(_pipe, "frames");
        if (_sink == 0 || gst_element_set_state(_pipe, 4) == 0) throw new IOException($"D3D12 startup failed for {clip}.");
        _clip = clip;
    }

    internal IVisionClassifiedFrame Read(string clip, long captureTicks, int width, int height, VisionColorRules rules)
    {
        if (_clip != clip) Open(clip, width, height);
        long expected = (long)Math.Round((captureTicks - _origin) * (1e9 / _hz));
        while (true)
        {
            if (_sample != 0) gst_mini_object_unref(_sample);
            _sample = gst_app_sink_try_pull_sample(_sink, 5_000_000_000);
            if (_sample == 0) throw new IOException($"No D3D12 frame at {expected} ns in {clip}.");
            nint buffer = gst_sample_get_buffer(_sample);
            long pts = XboxStatsCollector.PresentationTimestamp(buffer);
            if (pts < expected - 100_000) continue;
            if (pts > expected + 100_000) throw new InvalidDataException($"Frame mismatch in {clip}. Expected {expected} ns, got {pts} ns.");
            D3D12ClassifiedSurface.Scan(ref _surface, buffer, width, height, rules);
            _frames++;
            return this;
        }
    }

    internal void Check()
    {
        Console.WriteLine($"D3D12 frames {_frames}, tile requests {_tiles}, managed reads {_reads}, accepted batches {_accepted}/{_batches}, candidates {_curves}.");
        if (_frames == 0 || (_managed ? _reads == 0 : _tiles == 0) || _accepted == 0) throw new InvalidOperationException("Incomplete GPU coverage.");
    }

    private void Close()
    {
        (_surface as IDisposable)?.Dispose();
        _surface = null;
        if (_sample != 0) gst_mini_object_unref(_sample);
        if (_pipe != 0) gst_element_set_state(_pipe, 1);
        if (_sink != 0) gst_object_unref(_sink);
        if (_pipe != 0) gst_object_unref(_pipe);
        _sample = _sink = _pipe = 0;
        _clip = null;
    }

    public void Dispose() => Close();
}
