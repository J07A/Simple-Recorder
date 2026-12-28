using System.IO;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Windows.Storage.Streams;

namespace GrabadoraSencilla.Windows;

internal sealed class VideoRecorder : IDisposable
{
    private MediaCapture? capture;
    private MediaFrameReader? reader;
    private LowLagMediaRecording? recording;
    public event Action<byte[], int, int>? FrameReady;

    public async Task InitializeAsync(string cameraId, string? audioId)
    {
        Dispose();
        capture = new MediaCapture();
        var settings = new MediaCaptureInitializationSettings
        {
            VideoDeviceId = cameraId,
            StreamingCaptureMode = audioId is null ? StreamingCaptureMode.Video : StreamingCaptureMode.AudioAndVideo
        };
        if (audioId is not null) settings.AudioDeviceId = audioId;
        await capture.InitializeAsync(settings);
        var source = capture.FrameSources.Values.FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color);
        if (source is null) throw new InvalidOperationException("La cámara no entrega una fuente de video compatible.");
        reader = await capture.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
        reader.FrameArrived += Reader_FrameArrived;
        var status = await reader.StartAsync();
        if (status != MediaFrameReaderStartStatus.Success)
            throw new InvalidOperationException("No se pudo iniciar la vista previa de la cámara: " + status);
    }

    private void Reader_FrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap is null) return;
            using var converted = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            int width = converted.PixelWidth, height = converted.PixelHeight;
            if (width <= 0 || height <= 0 || width * height > 16_000_000) return;
            var buffer = new global::Windows.Storage.Streams.Buffer((uint)(width * height * 4));
            converted.CopyToBuffer(buffer);
            using var data = DataReader.FromBuffer(buffer);
            byte[] bytes = new byte[buffer.Length];
            data.ReadBytes(bytes);
            FrameReady?.Invoke(bytes, width, height);
        }
        catch { }
    }

    public async Task StartAsync(string path)
    {
        if (capture is null) throw new InvalidOperationException("Primero selecciona una cámara para activar la vista previa.");
        var folder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(path)!);
        var file = await folder.CreateFileAsync(Path.GetFileName(path), CreationCollisionOption.ReplaceExisting);
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Auto);
        recording = await capture.PrepareLowLagRecordToStorageFileAsync(profile, file);
        await recording.StartAsync();
    }

    public async Task StopAsync()
    {
        if (recording is null) return;
        await recording.StopAsync();
        await recording.FinishAsync();
        recording = null;
    }

    public void Dispose()
    {
        try { reader?.StopAsync().AsTask().GetAwaiter().GetResult(); } catch { }
        reader?.Dispose(); reader = null;
        capture?.Dispose(); capture = null;
        recording = null;
    }
}
