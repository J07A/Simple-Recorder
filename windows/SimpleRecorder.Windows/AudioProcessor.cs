namespace GrabadoraSencilla.Windows;

public sealed class ProcessingSettings
{
    public bool Enabled { get; set; }
    public bool HighPass { get; set; }
    public double HighPassHz { get; set; } = 80;
    public bool EqEnabled { get; set; }
    public double[] EqGain { get; set; } = [0, 0, 0, 0, 0];
    public bool CompressorEnabled { get; set; }
    public double ThresholdDb { get; set; } = -18;
    public double Ratio { get; set; } = 3;
}

internal sealed class AudioProcessor
{
    private readonly int channels;
    private readonly Biquad?[] hp;
    private readonly Biquad?[][] eq;
    private readonly ProcessingSettings settings;

    public AudioProcessor(int channels, double rate, ProcessingSettings settings)
    {
        this.channels = channels;
        this.settings = settings;
        hp = new Biquad?[channels];
        eq = Enumerable.Range(0, channels).Select(_ => new Biquad?[5]).ToArray();
        if (settings.HighPass)
            for (int ch = 0; ch < channels; ch++) hp[ch] = Biquad.HighPass(rate, settings.HighPassHz);
        if (settings.EqEnabled)
        {
            double[] centers = [80, 250, 1000, 4000, 12000];
            for (int ch = 0; ch < channels; ch++)
                for (int band = 0; band < 5; band++)
                    eq[ch][band] = Biquad.Peaking(rate, centers[band], 0.8, settings.EqGain[band]);
        }
    }

    public float Process(float input, int channel)
    {
        if (!settings.Enabled) return input;
        double x = input;
        if (hp[channel] is { } highPass) x = highPass.Process(x);
        if (settings.EqEnabled)
            foreach (var filter in eq[channel]) if (filter is not null) x = filter.Process(x);
        if (settings.CompressorEnabled)
        {
            double level = 20 * Math.Log10(Math.Max(1e-7, Math.Abs(x)));
            if (level > settings.ThresholdDb)
            {
                double compressed = settings.ThresholdDb + (level - settings.ThresholdDb) / Math.Max(1, settings.Ratio);
                x *= Math.Pow(10, (compressed - level) / 20);
            }
        }
        return (float)Math.Clamp(x, -1, 1);
    }

    private sealed class Biquad
    {
        private readonly double b0, b1, b2, a1, a2;
        private double x1, x2, y1, y2;
        private Biquad(double b0, double b1, double b2, double a0, double a1, double a2)
        {
            this.b0 = b0 / a0; this.b1 = b1 / a0; this.b2 = b2 / a0;
            this.a1 = a1 / a0; this.a2 = a2 / a0;
        }
        public double Process(double x)
        {
            double y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
            x2 = x1; x1 = x; y2 = y1; y1 = y;
            return y;
        }
        public static Biquad HighPass(double rate, double frequency)
        {
            double w = 2 * Math.PI * Math.Clamp(frequency, 20, rate * 0.45) / rate;
            double c = Math.Cos(w), s = Math.Sin(w), alpha = s / (2 * 0.70710678);
            return new Biquad((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + alpha, -2 * c, 1 - alpha);
        }
        public static Biquad Peaking(double rate, double frequency, double q, double gain)
        {
            double w = 2 * Math.PI * Math.Clamp(frequency, 20, rate * 0.45) / rate;
            double alpha = Math.Sin(w) / (2 * q), a = Math.Pow(10, gain / 40), c = Math.Cos(w);
            return new Biquad(1 + alpha * a, -2 * c, 1 - alpha * a,
                1 + alpha / a, -2 * c, 1 - alpha / a);
        }
    }
}
