using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage;

namespace GrabadoraSencilla.Windows;

internal sealed class VideoRecorder : IDisposable
{
    private MediaCapture? capture;
    private LowLagMediaRecording? recording;

    public async Task StartAsync(string cameraId, string? audioId, string path)
    {
        capture = new MediaCapture();
        var settings = new MediaCaptureInitializationSettings
        {
            VideoDeviceId = cameraId,
            StreamingCaptureMode = audioId is null ? StreamingCaptureMode.Video : StreamingCaptureMode.AudioAndVideo
        };
        if (audioId is not null) settings.AudioDeviceId = audioId;
        await capture.InitializeAsync(settings);
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Auto);
        var folderPath = Path.GetDirectoryName(path)!;
        var fileName = Path.GetFileName(path);
        var folder = await StorageFolder.GetFolderFromPathAsync(folderPath);
        var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
        recording = await capture.PrepareLowLagRecordToStorageFileAsync(profile, file);
        await recording.StartAsync();
    }

    public async Task StopAsync()
    {
        if (recording is not null)
        {
            await recording.StopAsync();
            await recording.FinishAsync();
            recording.Dispose();
            recording = null;
        }
        if (capture is not null)
        {
            await capture.StopRecordAsync();
            capture.Dispose();
            capture = null;
        }
    }

    public void Dispose()
    {
        recording?.Dispose();
        capture?.Dispose();
        recording = null;
        capture = null;
    }
}
