namespace Kettle.Capture;

/// <summary>
/// Sound measures for render checks. Integrated loudness follows ITU-R BS.1770-4 / EBU R128: K-weighting (a high
/// shelf and a high pass), 400 ms blocks every 100 ms, an absolute gate at −70 LUFS and a relative gate 10 LU below.
/// Written from the published recommendation; the filter parameters are the ones that reproduce its 48 kHz
/// coefficients at any sample rate.
/// </summary>
public static class Loudness
{
    /// <summary>Integrated loudness in LUFS of interleaved samples (1 or 2 channels); −∞ for silence.</summary>
    public static double Integrated(ReadOnlySpan<float> samples, int channels, int sampleRate)
    {
        int frames = samples.Length / channels;
        var (shelfB, shelfA) = HighShelf(sampleRate);
        var (passB, passA) = HighPass(sampleRate);
        int step = sampleRate / 10, block = step * 4;
        int steps = frames / step;
        if (steps < 4) return double.NegativeInfinity;
        // mean square of the K-weighted signal per 100 ms step, summed over channels (weights 1 for L and R)
        var stepPower = new double[steps];
        for (int c = 0; c < channels; c++)
        {
            double x1 = 0, x2 = 0, y1 = 0, y2 = 0, z1 = 0, z2 = 0;
            for (int i = 0; i < steps * step; i++)
            {
                double x = samples[i * channels + c];
                double y = shelfB[0] * x + shelfB[1] * x1 + shelfB[2] * x2 - shelfA[1] * y1 - shelfA[2] * y2;
                x2 = x1; x1 = x;
                double z = passB[0] * y + passB[1] * y1 + passB[2] * y2 - passA[1] * z1 - passA[2] * z2;
                y2 = y1; y1 = y; z2 = z1; z1 = z;
                stepPower[i / step] += z * z / block;
            }
        }
        int blocks = steps - 3;
        var power = new double[blocks];
        for (int b = 0; b < blocks; b++) power[b] = stepPower[b] + stepPower[b + 1] + stepPower[b + 2] + stepPower[b + 3];
        static double L(double p) => -0.691 + 10 * Math.Log10(p);
        double sum = 0; int n = 0;
        foreach (var p in power) if (p > 0 && L(p) > -70) { sum += p; n++; }
        if (n == 0) return double.NegativeInfinity;
        double relative = L(sum / n) - 10;
        sum = 0; n = 0;
        foreach (var p in power) if (p > 0 && L(p) > -70 && L(p) > relative) { sum += p; n++; }
        return n == 0 ? double.NegativeInfinity : L(sum / n);
    }

    /// <summary>A copy of <paramref name="samples"/> brought from <paramref name="measuredLufs"/> to
    /// <paramref name="targetLufs"/> by one gain, lowered if it would take a sample past <paramref name="ceilingDb"/>
    /// dBFS (held: true). A plain gain, so the loudness moves by exactly the gain.</summary>
    public static (float[] samples, bool held) Normalize(ReadOnlySpan<float> samples, double targetLufs, double measuredLufs, double ceilingDb)
    {
        double gainDb = targetLufs - measuredLufs, peak = PeakDb(samples);
        bool held = double.IsFinite(peak) && peak + gainDb > ceilingDb;
        if (held) gainDb = ceilingDb - peak;
        float gain = (float)Math.Pow(10, gainDb / 20);
        var o = new float[samples.Length];
        for (int i = 0; i < o.Length; i++) o[i] = samples[i] * gain;
        return (o, held);
    }

    /// <summary>The highest sample magnitude in dBFS.</summary>
    public static double PeakDb(ReadOnlySpan<float> samples)
    {
        float peak = 0;
        foreach (var s in samples) peak = Math.Max(peak, Math.Abs(s));
        return peak == 0 ? double.NegativeInfinity : 20 * Math.Log10(peak);
    }

    /// <summary>The first frame (sample index per channel) at or after <paramref name="from"/> where any channel's
    /// magnitude reaches <paramref name="threshold"/>; −1 if none.</summary>
    public static long Onset(ReadOnlySpan<float> samples, int channels, float threshold, long from = 0)
    {
        for (long i = from * channels; i < samples.Length; i++)
            if (Math.Abs(samples[(int)i]) >= threshold) return i / channels;
        return -1;
    }

    // BS.1770 stage 1: a high shelf (about +4 dB above 1.5 kHz) modelling the head; stage 2: the RLB high pass.
    public static (double[] b, double[] a) HighShelf(int rate)
    {
        const double G = 3.999843853973347, Q = 0.7071752369554196, fc = 1681.974450955533;
        double K = Math.Tan(Math.PI * fc / rate);
        double Vh = Math.Pow(10, G / 20), Vb = Math.Pow(Vh, 0.4996667741545416);
        double a0 = 1 + K / Q + K * K;
        return (new[] { (Vh + Vb * K / Q + K * K) / a0, 2 * (K * K - Vh) / a0, (Vh - Vb * K / Q + K * K) / a0 },
                new[] { 1.0, 2 * (K * K - 1) / a0, (1 - K / Q + K * K) / a0 });
    }

    public static (double[] b, double[] a) HighPass(int rate)
    {
        const double Q = 0.5003270373238773, fc = 38.13547087602444;
        double K = Math.Tan(Math.PI * fc / rate);
        double a0 = 1 + K / Q + K * K;
        return (new[] { 1.0, -2.0, 1.0 }, new[] { 1.0, 2 * (K * K - 1) / a0, (1 - K / Q + K * K) / a0 });
    }
}
