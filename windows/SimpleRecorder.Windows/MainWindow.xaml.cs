using Microsoft.Win32;
using NAudio.Wave;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Windows.Devices.Enumeration;
using System.Windows.Media.Imaging;

namespace GrabadoraSencilla.Windows;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<string> recent = [];
    private readonly List<InputDevice> audioDevices = [];
    private readonly List<CameraDevice> cameras = [];
    private readonly List<WinAudioDevice> winAudioDevices = [];
    private readonly Dictionary<string, Profile> profiles = [];
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private WaveInEvent? input;
    private WaveFileWriter? writer;
    private WaveOutEvent? monitorOutput;
    private BufferedWaveProvider? monitorBuffer;
    private AudioFileReader? playbackReader;
    private WaveOutEvent? playbackOutput;
    private VideoRecorder? videoRecorder;
    private AudioProcessor? processor;
    private string? temporaryWave;
    private DateTime startedAt;
    private bool recording;
    private bool inputMonitoring;
    private WriteableBitmap? previewBitmap;
    private int channelCount = 1;
    private readonly string statePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grabadora sencilla", "settings.json");

    public MainWindow()
    {
        InitializeComponent();
        TakesList.ItemsSource = recent;
        ModePicker.SelectedIndex = 0;
        FormatPicker.SelectedIndex = 0;
        ChannelPicker.SelectedIndex = 0;
        FolderBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Grabadora sencilla");
        clock.Tick += (_, _) => ClockText.Text = DateTime.Now.Subtract(startedAt).ToString(@"hh\:mm\:ss");
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) => Cleanup();
        HighPassSlider.ValueChanged += (_, _) => HighPassValue.Text = ((int)HighPassSlider.Value).ToString();
        ThresholdSlider.ValueChanged += (_, _) => ThresholdValue.Text = ((int)ThresholdSlider.Value).ToString();
        RatioSlider.ValueChanged += (_, _) => RatioValue.Text = $"{RatioSlider.Value:0.0}:1";
        Slider[] eq = [Eq0, Eq1, Eq2, Eq3, Eq4];
        TextBlock[] eqValues = [Eq0Value, Eq1Value, Eq2Value, Eq3Value, Eq4Value];
        for (int i = 0; i < eq.Length; i++)
        {
            int n = i;
            eq[n].ValueChanged += (_, _) => eqValues[n].Text = $"{eq[n].Value:0} dB";
        }
    }

    private async Task InitializeAsync()
    {
        Directory.CreateDirectory(FolderBox.Text);
        LoadState();
        EnumerateWaveInputs();
        try
        {
            var audio = await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture);
            winAudioDevices.AddRange(audio.Select(d => new WinAudioDevice(d.Id, d.Name)));
            VideoAudioPicker.ItemsSource = winAudioDevices;
            if (winAudioDevices.Count > 0) VideoAudioPicker.SelectedIndex = 0;
            var video = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            cameras.AddRange(video.Select(d => new CameraDevice(d.Id, d.Name)));
            CameraPicker.ItemsSource = cameras;
            CameraPicker.DisplayMemberPath = nameof(CameraDevice.Name);
            if (cameras.Count > 0) CameraPicker.SelectedIndex = 0;
        }
        catch (Exception ex) { StatusText.Text = "Windows no permitió enumerar cámara/micrófono: " + ex.Message; }
        ReloadRecent();
        RefreshProfiles();
        UpdateMode();
    }

    private void EnumerateWaveInputs()
    {
        audioDevices.Clear();
        AudioDevicePicker.Items.Clear();
        for (int i = 0; i < WaveIn.DeviceCount; i++)
        {
            var caps = WaveIn.GetCapabilities(i);
            var item = new InputDevice(i, caps.ProductName, caps.Channels);
            audioDevices.Add(item);
            AudioDevicePicker.Items.Add(item);
        }
        if (audioDevices.Count > 0) AudioDevicePicker.SelectedIndex = 0;
        if (audioDevices.Count == 0) StatusText.Text = "No se encontró ninguna entrada de audio.";
    }

    private async void ModePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateMode();
        await PrepareVideoPreviewAsync();
        if (ModePicker.SelectedIndex == 0 && !recording && MonitorCheck.IsChecked == true) StartAudioMonitor();
    }

    private void UpdateMode()
    {
        if (AudioDeviceRow is null) return;
        bool isVideo = ModePicker.SelectedIndex == 1;
        AudioDeviceRow.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        ChannelRow.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        FormatRow.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        VideoDeviceRow.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        VideoAudioRow.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        VideoPreviewBorder.Visibility = isVideo ? Visibility.Visible : Visibility.Collapsed;
        MonitorCheck.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        ProcessingBorder.Visibility = isVideo ? Visibility.Collapsed : Visibility.Visible;
        RecordButton.Content = recording ? "Detener y guardar" : (isVideo ? "Iniciar video" : "Iniciar grabación");
        DeviceSummary.Text = isVideo
            ? (CameraPicker.SelectedItem is CameraDevice c ? c.Name : "Sin cámara seleccionada")
            : (AudioDevicePicker.SelectedItem is InputDevice d ? $"{d.Name} · {(channelCount == 2 ? "Estéreo L/R" : "Mono")}" : "Sin dispositivo de audio");
    }

    private void AudioDevicePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateMode();
        if (!recording && inputMonitoring) { StopInputCapture(); StartAudioMonitor(); }
    }

    private async void CameraPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModePicker.SelectedIndex == 1 && IsLoaded) await PrepareVideoPreviewAsync();
        UpdateMode();
    }

    private async void VideoAudioPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModePicker.SelectedIndex == 1 && IsLoaded) await PrepareVideoPreviewAsync();
    }

    private async Task PrepareVideoPreviewAsync()
    {
        if (ModePicker.SelectedIndex != 1)
        {
            if (videoRecorder is not null && !recording) { videoRecorder.Dispose(); videoRecorder = null; CameraPreviewImage.Source = null; previewBitmap = null; }
            return;
        }
        if (recording || CameraPicker.SelectedItem is not CameraDevice camera) return;
        try
        {
            videoRecorder?.Dispose();
            videoRecorder = new VideoRecorder();
            videoRecorder.FrameReady += (pixels, width, height) => Dispatcher.InvokeAsync(() =>
            {
                if (previewBitmap is null || previewBitmap.PixelWidth != width || previewBitmap.PixelHeight != height)
                {
                    previewBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
                    CameraPreviewImage.Source = previewBitmap;
                }
                previewBitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
            });
            string? audioId = (VideoAudioPicker.SelectedItem as WinAudioDevice)?.Id;
            await videoRecorder.InitializeAsync(camera.Id, audioId);
            StatusText.Text = "Cámara lista · vista previa activa.";
        }
        catch (Exception ex)
        {
            videoRecorder?.Dispose(); videoRecorder = null;
            CameraPreviewImage.Source = null; previewBitmap = null;
            StatusText.Text = "No se pudo preparar la cámara: " + ex.Message;
        }
    }

    private void ChannelPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ChannelPicker.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int count)) channelCount = count;
        MeterMonoRow.Visibility = channelCount == 1 ? Visibility.Visible : Visibility.Collapsed;
        MeterStereoRows.Visibility = channelCount == 2 ? Visibility.Visible : Visibility.Collapsed;
        UpdateMode();
        if (!recording && inputMonitoring) { StopInputCapture(); StartAudioMonitor(); }
    }

    private void ProcessingEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (ProcessingPanel is not null) ProcessingPanel.Visibility = ProcessingEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (recording) await StopRecordingAsync();
        else await StartRecordingAsync();
    }

    private async Task StartRecordingAsync()
    {
        try
        {
            Directory.CreateDirectory(FolderBox.Text);
            string stem = SafeName(string.IsNullOrWhiteSpace(NameBox.Text) ? "Grabación" : NameBox.Text.Trim());
            string timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string extension = ModePicker.SelectedIndex == 1 ? ".mp4" : ".wav";
            string final = Path.Combine(FolderBox.Text, $"{stem}-{timestamp}{extension}");
            startedAt = DateTime.Now;
            if (ModePicker.SelectedIndex == 1)
            {
                if (CameraPicker.SelectedItem is not CameraDevice camera) throw new InvalidOperationException("Selecciona una cámara.");
                if (videoRecorder is null) await PrepareVideoPreviewAsync();
                if (videoRecorder is null) throw new InvalidOperationException("No se pudo preparar la cámara.");
                await videoRecorder.StartAsync(final);
                temporaryWave = final;
            }
            else
            {
                StopInputCapture();
                if (AudioDevicePicker.SelectedItem is not InputDevice device) throw new InvalidOperationException("Selecciona una entrada de audio.");
                if (channelCount > device.Channels) throw new InvalidOperationException($"La entrada seleccionada solo ofrece {device.Channels} canal(es).");
                var format = new WaveFormat(48000, 16, channelCount);
                input = new WaveInEvent { DeviceNumber = device.Index, WaveFormat = format, BufferMilliseconds = 50 };
                temporaryWave = Path.Combine(FolderBox.Text, $".{Guid.NewGuid():N}.wav");
                writer = new WaveFileWriter(temporaryWave, format);
                processor = new AudioProcessor(channelCount, format.SampleRate, ReadProcessing());
                input.DataAvailable += Input_DataAvailable;
                input.RecordingStopped += Input_RecordingStopped;
                if (MonitorCheck.IsChecked == true) StartMonitor(format);
                input.StartRecording();
            }
            recording = true;
            RecordButton.Content = "Detener y guardar";
            StatusText.Text = "Grabando…";
            NameBox.IsEnabled = false;
            clock.Start();
            UpdateMode();
        }
        catch (Exception ex) { StatusText.Text = "No se pudo iniciar: " + ex.Message; CleanupRecording(); }
    }

    private void Input_DataAvailable(object? sender, WaveInEventArgs e)
    {
        byte[] output = new byte[e.BytesRecorded];
        float left = 0, right = 0;
        for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
        {
            short value = BitConverter.ToInt16(e.Buffer, i);
            float sample = value / 32768f;
            int ch = (i / 2) % channelCount;
            float raw = Math.Abs(sample);
            if (ch == 0) left = Math.Max(left, raw); else right = Math.Max(right, raw);
            float processed = processor?.Process(sample, ch) ?? sample;
            short converted = (short)Math.Clamp((int)Math.Round(processed * 32767), short.MinValue, short.MaxValue);
            output[i] = (byte)(converted & 0xff);
            output[i + 1] = (byte)((converted >> 8) & 0xff);
        }
        lock (this)
        {
            writer?.Write(output, 0, output.Length);
            if (monitorBuffer is not null) monitorBuffer.AddSamples(output, 0, output.Length);
        }
        Dispatcher.BeginInvoke(() => UpdateMeters(left, right));
    }

    private void UpdateMeters(float left, float right)
    {
        double ldb = ToDb(left), rdb = ToDb(right);
        if (channelCount == 1)
        {
            MonoMeter.Value = ldb;
            MonoDbText.Text = ldb <= -120 ? "−∞ dBFS" : $"{ldb:0.0} dBFS";
        }
        else
        {
            LeftMeter.Value = ldb; RightMeter.Value = rdb;
            LeftDbText.Text = ldb <= -120 ? "−∞" : $"{ldb:0.0}";
            RightDbText.Text = rdb <= -120 ? "−∞" : $"{rdb:0.0}";
        }
    }

    private void StartMonitor(WaveFormat format)
    {
        monitorBuffer = new BufferedWaveProvider(format) { DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(2) };
        monitorOutput = new WaveOutEvent();
        monitorOutput.Init(monitorBuffer);
        monitorOutput.Play();
    }

    private async Task StopRecordingAsync()
    {
        clock.Stop();
        try
        {
            if (input is not null)
            {
                input.StopRecording();
                input.Dispose(); input = null;
                inputMonitoring = false;
                lock (this) { writer?.Dispose(); writer = null; }
                StopMonitor();
                string wav = temporaryWave!;
                string format = ((FormatPicker.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "WAV");
                if (format.StartsWith("MP3", StringComparison.OrdinalIgnoreCase) || format.StartsWith("M4A", StringComparison.OrdinalIgnoreCase))
                {
                    string ext = format.StartsWith("MP3", StringComparison.OrdinalIgnoreCase) ? ".mp3" : ".m4a";
                    string output = Path.Combine(FolderBox.Text, $"{SafeName(string.IsNullOrWhiteSpace(NameBox.Text) ? "Grabación" : NameBox.Text.Trim())}-{startedAt:yyyyMMdd-HHmmss}{ext}");
                    using var reader = new WaveFileReader(wav);
                    if (ext == ".mp3") MediaFoundationEncoder.EncodeToMp3(reader, output, 192000);
                    else MediaFoundationEncoder.EncodeToAac(reader, output, 192000);
                    File.Delete(wav);
                }
                else
                {
                    string output = Path.Combine(FolderBox.Text, $"{SafeName(string.IsNullOrWhiteSpace(NameBox.Text) ? "Grabación" : NameBox.Text.Trim())}-{startedAt:yyyyMMdd-HHmmss}.wav");
                    File.Move(wav, output, true);
                }
            }
            else if (videoRecorder is not null)
            {
                await videoRecorder.StopAsync(); videoRecorder.Dispose(); videoRecorder = null;
            }
            StatusText.Text = "Grabación guardada.";
            NameBox.Clear();
            ReloadRecent();
        }
        catch (Exception ex) { StatusText.Text = "Error al guardar: " + ex.Message; CleanupRecording(); }
        finally { recording = false; NameBox.IsEnabled = true; RecordButton.Content = ModePicker.SelectedIndex == 1 ? "Iniciar video" : "Iniciar grabación"; }
    }

    private void Input_RecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null) Dispatcher.BeginInvoke(() => StatusText.Text = "Error de entrada: " + e.Exception.Message);
    }

    private void StopMonitor()
    {
        monitorOutput?.Stop(); monitorOutput?.Dispose(); monitorOutput = null; monitorBuffer = null;
    }

    private void MonitorCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (recording) return;
        if (MonitorCheck.IsChecked == true) StartAudioMonitor();
        else StopInputCapture();
    }

    private void CheckInputButton_Click(object sender, RoutedEventArgs e)
    {
        if (recording) return;
        if (inputMonitoring) { StopInputCapture(); CheckInputButton.Content = "Comprobar entrada"; StatusText.Text = "Entrada detenida."; }
        else { MonitorCheck.IsChecked = false; StartAudioMonitor(); CheckInputButton.Content = "Detener comprobación"; }
    }

    private void StartAudioMonitor()
    {
        if (recording || inputMonitoring) return;
        try
        {
            if (AudioDevicePicker.SelectedItem is not InputDevice device) throw new InvalidOperationException("Selecciona una entrada de audio.");
            if (channelCount > device.Channels) throw new InvalidOperationException($"La entrada seleccionada solo ofrece {device.Channels} canal(es).");
            var format = new WaveFormat(48000, 16, channelCount);
            input = new WaveInEvent { DeviceNumber = device.Index, WaveFormat = format, BufferMilliseconds = 50 };
            processor = new AudioProcessor(channelCount, format.SampleRate, ReadProcessing());
            input.DataAvailable += Input_DataAvailable;
            input.RecordingStopped += Input_RecordingStopped;
            if (MonitorCheck.IsChecked == true) StartMonitor(format);
            input.StartRecording();
            inputMonitoring = true;
            StatusText.Text = "Entrada activa · habla para comprobar el nivel.";
        }
        catch (Exception ex) { StatusText.Text = "No se pudo abrir la entrada: " + ex.Message; StopInputCapture(); }
    }

    private void StopInputCapture()
    {
        if (recording) return;
        try { input?.StopRecording(); } catch { }
        input?.Dispose(); input = null;
        inputMonitoring = false;
        StopMonitor();
        CheckInputButton.Content = "Comprobar entrada";
        MonoMeter.Value = LeftMeter.Value = RightMeter.Value = -60;
        MonoDbText.Text = "−∞ dBFS"; LeftDbText.Text = RightDbText.Text = "−∞";
    }

    private ProcessingSettings ReadProcessing() => new()
    {
        Enabled = ProcessingEnabled.IsChecked == true,
        HighPass = HighPassEnabled.IsChecked == true,
        HighPassHz = HighPassSlider.Value,
        EqEnabled = EqEnabled.IsChecked == true,
        EqGain = [Eq0.Value, Eq1.Value, Eq2.Value, Eq3.Value, Eq4.Value],
        CompressorEnabled = CompressorEnabled.IsChecked == true,
        ThresholdDb = ThresholdSlider.Value,
        Ratio = RatioSlider.Value
    };

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = Directory.Exists(FolderBox.Text) ? FolderBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) };
        if (dialog.ShowDialog(this) == true) { FolderBox.Text = dialog.FolderName; Directory.CreateDirectory(FolderBox.Text); ReloadRecent(); SaveState(); }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(FolderBox.Text);
        Process.Start(new ProcessStartInfo(FolderBox.Text) { UseShellExecute = true });
    }

    private void RefreshTakes_Click(object sender, RoutedEventArgs e) => ReloadRecent();

    private void ReloadRecent()
    {
        if (!Directory.Exists(FolderBox.Text)) return;
        recent.Clear();
        foreach (var file in Directory.EnumerateFiles(FolderBox.Text).Where(f => new[] { ".wav", ".mp3", ".m4a", ".mp4" }.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).OrderByDescending(File.GetLastWriteTime).Take(20))
            recent.Add(file);
    }

    private void TakesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (TakesList.SelectedItem is not string selected) return;
        string path = selected;
        if (!File.Exists(path)) return;
        if (Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return;
        }
        try
        {
            StopPlayback();
            playbackReader = new AudioFileReader(path);
            playbackOutput = new WaveOutEvent();
            playbackOutput.Init(playbackReader);
            playbackOutput.PlaybackStopped += (_, _) => Dispatcher.BeginInvoke(StopPlayback);
            playbackOutput.Play();
        }
        catch (Exception ex) { StatusText.Text = "No se pudo reproducir: " + ex.Message; }
    }

    private void StopPlayback()
    {
        playbackOutput?.Stop(); playbackOutput?.Dispose(); playbackOutput = null;
        playbackReader?.Dispose(); playbackReader = null;
    }

    private void RefreshProfiles()
    {
        ProfilePicker.ItemsSource = null;
        ProfilePicker.ItemsSource = profiles.Keys.OrderBy(x => x).ToList();
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        string name = Microsoft.VisualBasic.Interaction.InputBox("Nombre del perfil", "Guardar perfil", "Mi perfil").Trim();
        if (name.Length == 0) return;
        profiles[name] = new Profile((AudioDevicePicker.SelectedItem as InputDevice)?.Index ?? 0, channelCount, FormatPicker.SelectedIndex, FolderBox.Text, ReadProcessing());
        SaveState(); RefreshProfiles(); ProfilePicker.SelectedItem = name;
    }

    private void LoadProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilePicker.SelectedItem is not string name || !profiles.TryGetValue(name, out var p)) return;
        AudioDevicePicker.SelectedItem = audioDevices.FirstOrDefault(d => d.Index == p.DeviceIndex);
        channelCount = p.ChannelCount; ChannelPicker.SelectedIndex = channelCount == 2 ? 1 : 0;
        FormatPicker.SelectedIndex = Math.Clamp(p.FormatIndex, 0, 2); FolderBox.Text = p.Folder;
        var s = p.Processing;
        ProcessingEnabled.IsChecked = s.Enabled; HighPassEnabled.IsChecked = s.HighPass; HighPassSlider.Value = s.HighPassHz;
        EqEnabled.IsChecked = s.EqEnabled;
        Eq0.Value = s.EqGain.ElementAtOrDefault(0); Eq1.Value = s.EqGain.ElementAtOrDefault(1); Eq2.Value = s.EqGain.ElementAtOrDefault(2); Eq3.Value = s.EqGain.ElementAtOrDefault(3); Eq4.Value = s.EqGain.ElementAtOrDefault(4);
        CompressorEnabled.IsChecked = s.CompressorEnabled; ThresholdSlider.Value = s.ThresholdDb; RatioSlider.Value = s.Ratio;
        ReloadRecent(); UpdateMode(); SaveState();
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilePicker.SelectedItem is string name) { profiles.Remove(name); RefreshProfiles(); SaveState(); }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show("Elige la entrada, carpeta y formato en la pantalla principal. En Windows, habilita el acceso de escritorio al micrófono y a la cámara en Configuración > Privacidad y seguridad.", "Ajustes", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void LoadState()
    {
        try
        {
            if (!File.Exists(statePath)) return;
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(statePath));
            if (state is null) return;
            if (Directory.Exists(state.Folder)) FolderBox.Text = state.Folder;
            if (state.ChannelCount == 2) { channelCount = 2; ChannelPicker.SelectedIndex = 1; }
            FormatPicker.SelectedIndex = Math.Clamp(state.FormatIndex, 0, 2);
            foreach (var pair in state.Profiles) profiles[pair.Key] = pair.Value;
        }
        catch { }
    }

    private void SaveState()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
            var state = new State { Folder = FolderBox.Text, ChannelCount = channelCount, FormatIndex = FormatPicker.SelectedIndex, Profiles = profiles };
            File.WriteAllText(statePath, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { StatusText.Text = "No se pudieron guardar los ajustes: " + ex.Message; }
    }

    private void CleanupRecording()
    {
        try { input?.StopRecording(); } catch { }
        input?.Dispose(); input = null;
        lock (this) { writer?.Dispose(); writer = null; }
        StopMonitor(); videoRecorder?.Dispose(); videoRecorder = null;
        recording = false; clock.Stop(); NameBox.IsEnabled = true;
    }

    private void Cleanup() { SaveState(); CleanupRecording(); StopPlayback(); }

    private static double ToDb(float peak) => peak <= 0 ? -120 : Math.Max(-120, 20 * Math.Log10(peak));
    private static string SafeName(string value)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) value = value.Replace(c, '_');
        return string.IsNullOrWhiteSpace(value) ? "Grabación" : value;
    }

    private sealed record InputDevice(int Index, string Name, int Channels)
    { public override string ToString() => $"{Name} ({Channels} ch)"; }
    private sealed record CameraDevice(string Id, string Name)
    { public override string ToString() => Name; }
    private sealed record WinAudioDevice(string Id, string Name);
    private sealed class Profile
    {
        public int DeviceIndex { get; set; }
        public int ChannelCount { get; set; }
        public int FormatIndex { get; set; }
        public string Folder { get; set; } = "";
        public ProcessingSettings Processing { get; set; } = new();
        public Profile() { }
        public Profile(int deviceIndex, int channelCount, int formatIndex, string folder, ProcessingSettings processing)
        { DeviceIndex = deviceIndex; ChannelCount = channelCount; FormatIndex = formatIndex; Folder = folder; Processing = processing; }
    }
    private sealed class State
    {
        public string Folder { get; set; } = "";
        public int ChannelCount { get; set; } = 1;
        public int FormatIndex { get; set; }
        public Dictionary<string, Profile> Profiles { get; set; } = [];
    }
}
