using System.Runtime.InteropServices.WindowsRuntime;
using Claudive.Core.Camera;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Claudive.App;

/// <summary>
/// The webcam through Windows' own camera support (Windows.Media.Capture). Frames are kept in
/// memory only, newest one at a time.
/// </summary>
public sealed class WinCamera : ICameraSource
{
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private volatile CameraFrame? _latest;
    private long _number;

    public CameraFrame? Latest => _latest;
    public event Action? FrameArrived;

    /// <summary>The cameras Windows knows, as (id, name).</summary>
    public static async Task<List<(string Id, string Name)>> ListAsync()
    {
        try
        {
            var all = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            return all.Where(d => d.IsEnabled).Select(d => (d.Id, d.Name)).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return []; }
    }

    public async Task StartAsync(string? device, CancellationToken ct)
    {
        await StopAsync();
        _latest = null;
        try
        {
            var groups = await MediaFrameSourceGroup.FindAllAsync();
            var choices = groups
                .Select(g => (Group: g, Info: g.SourceInfos.FirstOrDefault(i => i.SourceKind == MediaFrameSourceKind.Color
                                                                            && i.MediaStreamType is MediaStreamType.VideoRecord or MediaStreamType.VideoPreview)))
                .Where(x => x.Info != null).ToList();
            if (choices.Count == 0) throw new CameraException("No camera was found. Plug one in, or check it in Windows Device Manager.");
            var pick = device == null ? choices[0]
                : choices.FirstOrDefault(c => c.Info!.DeviceInformation?.Id == device || c.Group.Id == device) is { Group: not null } found ? found : choices[0];

            _capture = new MediaCapture();
            await _capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                SourceGroup = pick.Group,
                SharingMode = MediaCaptureSharingMode.ExclusiveControl,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                StreamingCaptureMode = StreamingCaptureMode.Video,
            });
            ct.ThrowIfCancellationRequested();
            var source = _capture.FrameSources[pick.Info!.Id];
            // A modest size is plenty for Claude and keeps the copy per frame small.
            var format = source.SupportedFormats
                .Where(f => f.VideoFormat.Width is >= 480 and <= 1280 && f.FrameRate.Denominator > 0 && f.FrameRate.Numerator / (double)f.FrameRate.Denominator >= 14)
                .OrderBy(f => Math.Abs((int)f.VideoFormat.Width - 960))
                .FirstOrDefault();
            if (format != null)
            {
                try { await source.SetFormatAsync(format); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            }
            _reader = await _capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
            _reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            _reader.FrameArrived += OnFrame;
            var status = await _reader.StartAsync();
            if (status != MediaFrameReaderStartStatus.Success)
            {
                await StopAsync();
                throw new CameraException(status == MediaFrameReaderStartStatus.ExclusiveControlNotAvailable
                    ? "Another app is using the camera. Close it and try again."
                    : $"The camera did not start ({status}).");
            }
        }
        catch (UnauthorizedAccessException)
        {
            await StopAsync();
            throw new CameraException("Windows blocks the camera for desktop apps. Turn on Settings > Privacy & security > Camera > Let desktop apps access your camera.");
        }
        catch (Exception ex) when (ex is not CameraException and not OperationCanceledException and not OutOfMemoryException)
        {
            await StopAsync();
            throw new CameraException("The camera did not start: " + ex.Message.Trim());
        }
    }

    private void OnFrame(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap == null) return;
            SoftwareBitmap? converted = null;
            try
            {
                var bgra = bitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8 ? bitmap
                    : converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                var bytes = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
                bgra.CopyToBuffer(bytes.AsBuffer());
                _latest = new CameraFrame(bytes, bgra.PixelWidth, bgra.PixelHeight, Interlocked.Increment(ref _number));
            }
            finally { converted?.Dispose(); }
            FrameArrived?.Invoke();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A lost frame is not worth stopping for; the next one comes in a moment.
        }
    }

    public async Task StopAsync()
    {
        var reader = _reader;
        var capture = _capture;
        _reader = null;
        _capture = null;
        _latest = null;
        if (reader != null)
        {
            reader.FrameArrived -= OnFrame;
            try { await reader.StopAsync(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            reader.Dispose();
        }
        capture?.Dispose();
    }
}
