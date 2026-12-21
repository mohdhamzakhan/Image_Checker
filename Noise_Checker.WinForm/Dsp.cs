using System.Text.Json.Serialization;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Noise_Checker;

// ════════════════════════════════════════════════════════════════════════════
//  SETTINGS (saved inside the model's .json, so training and live use always match)
// ════════════════════════════════════════════════════════════════════════════
public sealed class SoundConfig
{
    /// <summary>All audio is converted to this rate. Must be at least 2x the highest frequency of the noise.</summary>
    public int SampleRate { get; set; } = 22050;
    /// <summary>Length of one analysed piece of sound.</summary>
    public double WindowSeconds { get; set; } = 1.0;
    /// <summary>Step between pieces (overlap = window - hop).</summary>
    public double HopSeconds { get; set; } = 0.5;
    public int FftSize { get; set; } = 1024;
    public int HopLength { get; set; } = 256;
    public int MelBands { get; set; } = 40;
    public int MfccCount { get; set; } = 13;
    public double MinFreq { get; set; } = 50;
    /// <summary>0 = up to the Nyquist frequency.</summary>
    public double MaxFreq { get; set; } = 0;
    /// <summary>A clip's NG score = average of its K highest window scores.</summary>
    public int TopK { get; set; } = 3;
    /// <summary>Extra gain/noise-shifted copies of every TRAINING clip (never used for testing).</summary>
    public int AugmentCopies { get; set; } = 2;
    /// <summary>The NG threshold is the highest one that still catches this share of NG clips.</summary>
    public double MinNgRecall { get; set; } = 0.95;
    public int CvFolds { get; set; } = 5;

    [JsonIgnore] public int WindowSamples => Math.Max(1, (int)Math.Round(WindowSeconds * SampleRate));
    [JsonIgnore] public int HopSamples => Math.Max(1, (int)Math.Round(HopSeconds * SampleRate));
}

// ════════════════════════════════════════════════════════════════════════════
//  AUDIO FILE LOADING + RESAMPLING
// ════════════════════════════════════════════════════════════════════════════
public static class AudioIO
{
    /// <summary>Reads wav/mp3/m4a/... as mono float samples (-1..1) at targetRate.</summary>
    public static float[] LoadMono(string path, int targetRate)
    {
        using var reader = new AudioFileReader(path);
        int ch = Math.Max(1, reader.WaveFormat.Channels);
        int rate = reader.WaveFormat.SampleRate;

        var mono = new List<float>();
        var buf = new float[rate * ch];
        int n;
        while ((n = reader.Read(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i + ch <= n; i += ch)
            {
                float s = 0;
                for (int c = 0; c < ch; c++) s += buf[i + c];
                mono.Add(s / ch);
            }
        }
        return Resample(mono.ToArray(), rate, targetRate);
    }

    public static float[] Resample(float[] mono, int fromRate, int toRate)
    {
        if (fromRate == toRate || mono.Length == 0) return mono;

        var resampler = new WdlResamplingSampleProvider(new ArrayProvider(mono, fromRate), toRate);
        var result = new List<float>((int)((long)mono.Length * toRate / fromRate) + 1024);
        var buf = new float[4096];
        int n;
        while ((n = resampler.Read(buf, 0, buf.Length)) > 0)
            for (int i = 0; i < n; i++) result.Add(buf[i]);
        return result.ToArray();
    }

    private sealed class ArrayProvider : ISampleProvider
    {
        private readonly float[] _data;
        private int _pos;
        public ArrayProvider(float[] data, int rate)
        {
            _data = data;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
        }
        public WaveFormat WaveFormat { get; }
        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, _data.Length - _pos);
            if (n <= 0) return 0;
            Array.Copy(_data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
    }
}

// ════════════════════════════════════════════════════════════════════════════
//  FFT (radix-2, in place)
// ════════════════════════════════════════════════════════════════════════════
internal static class Fft
{
    public static void Transform(double[] re, double[] im)
    {
        int n = re.Length;

        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            double wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = i + k + len / 2;
                    double tr = re[b] * cr - im[b] * ci;
                    double ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    double ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = ncr;
                }
            }
        }
    }
}

// ════════════════════════════════════════════════════════════════════════════
//  FEATURES: one window of sound  ->  one list of numbers
//  (the "picture of the sound": loudness per frequency band, its variation,
//   its peaks (clicks!), MFCCs, brightness, noisiness, crest factor)
// ════════════════════════════════════════════════════════════════════════════
public sealed class FeatureExtractor
{
    private readonly SoundConfig _c;
    private readonly double[] _hann;
    private readonly double[][] _mel;
    private readonly int[] _melStart, _melEnd;
    private readonly double[][] _dct;
    private readonly double[] _freq;

    public int FeatureCount => 3 * _c.MelBands + 2 * _c.MfccCount + 6;

    public FeatureExtractor(SoundConfig c)
    {
        _c = c;
        int n = c.FftSize, bins = n / 2 + 1, m = c.MelBands, k = c.MfccCount;

        _hann = new double[n];
        for (int i = 0; i < n; i++) _hann[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1));

        _freq = new double[bins];
        for (int i = 0; i < bins; i++) _freq[i] = (double)i * c.SampleRate / n;

        double fmax = c.MaxFreq > 0 ? Math.Min(c.MaxFreq, c.SampleRate / 2.0) : c.SampleRate / 2.0;
        double mlo = HzToMel(c.MinFreq), mhi = HzToMel(fmax);
        var pts = new int[m + 2];
        for (int i = 0; i < m + 2; i++)
        {
            double hz = MelToHz(mlo + (mhi - mlo) * i / (m + 1));
            pts[i] = Math.Min(n / 2, (int)Math.Floor((n + 1) * hz / c.SampleRate));
        }

        _mel = new double[m][];
        _melStart = new int[m];
        _melEnd = new int[m];
        for (int mi = 1; mi <= m; mi++)
        {
            int l = pts[mi - 1], ce = pts[mi], r = pts[mi + 1];
            var fb = new double[bins];
            for (int b = l; b < ce; b++) fb[b] = (double)(b - l) / Math.Max(1, ce - l);
            for (int b = ce; b < r; b++) fb[b] = (double)(r - b) / Math.Max(1, r - ce);
            _mel[mi - 1] = fb;
            _melStart[mi - 1] = l;
            _melEnd[mi - 1] = Math.Min(bins, Math.Max(r, l + 1));
        }

        _dct = new double[k][];
        for (int ki = 0; ki < k; ki++)
        {
            _dct[ki] = new double[m];
            for (int ni = 0; ni < m; ni++)
                _dct[ki][ni] = Math.Cos(Math.PI / m * (ni + 0.5) * ki);
        }
    }

    private static double HzToMel(double f) => 2595.0 * Math.Log10(1.0 + f / 700.0);
    private static double MelToHz(double m) => 700.0 * (Math.Pow(10.0, m / 2595.0) - 1.0);

    /// <summary>Cuts a recording into windows (a short recording becomes one zero-padded window).</summary>
    public List<float[]> ExtractWindows(float[] mono)
    {
        int w = _c.WindowSamples, h = _c.HopSamples;
        var result = new List<float[]>();

        if (mono.Length < w)
        {
            var padded = new float[w];
            Array.Copy(mono, padded, mono.Length);
            result.Add(Extract(padded));
            return result;
        }

        for (int s = 0; s + w <= mono.Length; s += h)
        {
            var seg = new float[w];
            Array.Copy(mono, s, seg, 0, w);
            result.Add(Extract(seg));
        }
        return result;
    }

    /// <summary>Loudness (dB) of every mel band for every frame: [frames, bands]. Used to draw the sound picture.</summary>
    public float[,] LogMel(float[] x)
    {
        int N = _c.FftSize, H = _c.HopLength, M = _c.MelBands, bins = N / 2 + 1;
        int frames = 1 + Math.Max(0, (x.Length - N) / H);
        var result = new float[frames, M];
        var re = new double[N];
        var im = new double[N];
        var p = new double[bins];

        for (int f = 0; f < frames; f++)
        {
            int start = f * H;
            for (int i = 0; i < N; i++)
            {
                int idx = start + i;
                re[i] = idx < x.Length ? x[idx] * _hann[i] : 0.0;
                im[i] = 0.0;
            }
            Fft.Transform(re, im);
            for (int k = 0; k < bins; k++) p[k] = re[k] * re[k] + im[k] * im[k];

            for (int m = 0; m < M; m++)
            {
                double e = 0;
                var fb = _mel[m];
                for (int k = _melStart[m]; k < _melEnd[m]; k++) e += fb[k] * p[k];
                result[f, m] = (float)(10.0 * Math.Log10(e + 1e-10));
            }
        }
        return result;
    }

    public float[] Extract(float[] x)
    {
        int N = _c.FftSize, H = _c.HopLength, M = _c.MelBands, K = _c.MfccCount, bins = N / 2 + 1;
        int frames = 1 + Math.Max(0, (x.Length - N) / H);

        var re = new double[N];
        var im = new double[N];
        var p = new double[bins];
        var lm = new double[M];

        var lmSum = new double[M];
        var lmSq = new double[M];
        var lmMax = new double[M];
        Array.Fill(lmMax, double.NegativeInfinity);
        var mfSum = new double[K];
        var mfSq = new double[K];
        double centSum = 0, centSq = 0, flatSum = 0;

        for (int f = 0; f < frames; f++)
        {
            int start = f * H;
            for (int i = 0; i < N; i++)
            {
                int idx = start + i;
                re[i] = idx < x.Length ? x[idx] * _hann[i] : 0.0;
                im[i] = 0.0;
            }
            Fft.Transform(re, im);

            double psum = 0, wsum = 0, logsum = 0;
            for (int k = 0; k < bins; k++)
            {
                double v = re[k] * re[k] + im[k] * im[k];
                p[k] = v;
                psum += v;
                wsum += v * _freq[k];
                logsum += Math.Log(v + 1e-12);
            }
            double cent = wsum / (psum + 1e-12);
            double flat = Math.Exp(logsum / bins) / (psum / bins + 1e-12);
            centSum += cent; centSq += cent * cent; flatSum += flat;

            for (int m = 0; m < M; m++)
            {
                double e = 0;
                var fb = _mel[m];
                for (int k = _melStart[m]; k < _melEnd[m]; k++) e += fb[k] * p[k];
                double l = 10.0 * Math.Log10(e + 1e-10);
                lm[m] = l;
                lmSum[m] += l; lmSq[m] += l * l;
                if (l > lmMax[m]) lmMax[m] = l;
            }

            for (int k = 0; k < K; k++)
            {
                double s = 0;
                var d = _dct[k];
                for (int m = 0; m < M; m++) s += d[m] * lm[m];
                mfSum[k] += s; mfSq[k] += s * s;
            }
        }

        double energy = 0, peak = 0;
        int crossings = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double v = x[i];
            energy += v * v;
            if (v * v > peak) peak = v * v;
            if (i > 0 && Math.Sign(x[i]) != Math.Sign(x[i - 1])) crossings++;
        }
        double rmsDb = 10.0 * Math.Log10(energy / Math.Max(1, x.Length) + 1e-12);
        double crest = 10.0 * Math.Log10(peak + 1e-12) - rmsDb;
        double zcr = x.Length > 1 ? (double)crossings / (x.Length - 1) : 0;

        static double Std(double sum, double sq, int n)
        {
            double mean = sum / n;
            return Math.Sqrt(Math.Max(0, sq / n - mean * mean));
        }

        var o = new float[FeatureCount];
        int q = 0;
        for (int m = 0; m < M; m++) o[q++] = (float)(lmSum[m] / frames);
        for (int m = 0; m < M; m++) o[q++] = (float)Std(lmSum[m], lmSq[m], frames);
        for (int m = 0; m < M; m++) o[q++] = (float)lmMax[m];
        for (int k = 0; k < K; k++) o[q++] = (float)(mfSum[k] / frames);
        for (int k = 0; k < K; k++) o[q++] = (float)Std(mfSum[k], mfSq[k], frames);
        o[q++] = (float)(centSum / frames);
        o[q++] = (float)Std(centSum, centSq, frames);
        o[q++] = (float)(flatSum / frames);
        o[q++] = (float)zcr;
        o[q++] = (float)rmsDb;
        o[q++] = (float)crest;
        return o;
    }
}
