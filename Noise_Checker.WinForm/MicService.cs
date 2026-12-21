using NAudio.Wave;

namespace Noise_Checker.WinForm;

/// <summary>Records from a microphone into a 60-second ring buffer and measures the level.</summary>
public sealed class MicService : IDisposable
{
    private WaveInEvent? _in;
    private readonly object _lock = new();
    private float[] _ring = Array.Empty<float>();
    private long _written;
    private double _peakDb = -120;

    public int CaptureRate { get; private set; }
    public bool IsRunning => _in != null;
    public double CurrentDb { get; private set; } = -120;

    public static List<string> Devices()
    {
        var list = new List<string>();
        for (int i = 0; i < WaveInEvent.DeviceCount; i++)
            list.Add(WaveInEvent.GetCapabilities(i).ProductName);
        return list;
    }

    /// <summary>deviceIndex -1 = Windows default microphone.</summary>
    public void Start(int deviceIndex, int preferredRate)
    {
        Stop();
        Exception? last = null;
        foreach (int rate in new[] { preferredRate, 44100, 48000 }.Distinct())
        {
            try
            {
                StartAt(deviceIndex, rate);
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                Stop();
            }
        }
        throw new InvalidOperationException("Could not open the microphone: " + last?.Message);
    }

    private void StartAt(int deviceIndex, int rate)
    {
        CaptureRate = rate;
        lock (_lock)
        {
            _ring = new float[rate * 60];
            _written = 0;
            _peakDb = -120;
        }

        _in = new WaveInEvent
        {
            DeviceNumber = deviceIndex,
            WaveFormat = new WaveFormat(rate, 16, 1),
            BufferMilliseconds = 50,
            NumberOfBuffers = 3
        };
        _in.DataAvailable += OnData;
        _in.StartRecording();
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        int n = e.BytesRecorded / 2;
        if (n <= 0) return;

        double sum = 0;
        lock (_lock)
        {
            for (int i = 0; i < n; i++)
            {
                float v = BitConverter.ToInt16(e.Buffer, i * 2) / 32768f;
                _ring[(int)(_written % _ring.Length)] = v;
                _written++;
                sum += (double)v * v;
            }
            double db = 10 * Math.Log10(sum / n + 1e-12);
            CurrentDb = db;
            if (db > _peakDb) _peakDb = db;
        }
    }

    /// <summary>Loudest 50 ms block since the last call (so short clicks are not missed).</summary>
    public double ConsumePeakDb()
    {
        lock (_lock)
        {
            double p = _peakDb;
            _peakDb = -120;
            return p;
        }
    }

    /// <summary>The last N seconds of sound as mono floats at targetRate.</summary>
    public float[] GetLast(double seconds, int targetRate)
    {
        float[] raw;
        lock (_lock)
        {
            int want = (int)Math.Min(seconds * CaptureRate, Math.Min(_written, _ring.Length));
            raw = new float[Math.Max(0, want)];
            long start = _written - raw.Length;
            for (int i = 0; i < raw.Length; i++)
                raw[i] = _ring[(int)((start + i) % _ring.Length)];
        }
        return CaptureRate == targetRate ? raw : AudioIO.Resample(raw, CaptureRate, targetRate);
    }

    public void Stop()
    {
        var w = _in;
        _in = null;
        if (w == null) return;
        try { w.DataAvailable -= OnData; w.StopRecording(); } catch { }
        try { w.Dispose(); } catch { }
        CurrentDb = -120;
    }

    public void Dispose() => Stop();
}

public static class WavUtil
{
    /// <summary>Saves mono 16-bit PCM wav (plays in any player, readable by the trainer).</summary>
    public static void Save(string path, float[] samples, int rate)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pcm = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++)
            pcm[i] = (short)Math.Clamp((int)Math.Round(samples[i] * 32767.0), -32768, 32767);

        using var w = new WaveFileWriter(path, new WaveFormat(rate, 16, 1));
        w.WriteSamples(pcm, 0, pcm.Length);
    }
}

public static class Spectrogram
{
    /// <summary>Colour picture of the sound: time left to right, low pitch at the bottom, loud = red.</summary>
    public static Bitmap Render(float[,] db)
    {
        int frames = db.GetLength(0), mels = db.GetLength(1);
        var bmp = new Bitmap(Math.Max(1, frames), Math.Max(1, mels));

        float max = float.NegativeInfinity;
        foreach (var v in db) if (v > max) max = v;
        float min = max - 70f;

        for (int f = 0; f < frames; f++)
            for (int m = 0; m < mels; m++)
            {
                double t = (db[f, m] - min) / (max - min);
                bmp.SetPixel(f, mels - 1 - m, Heat(t));
            }
        return bmp;
    }

    private static Color Heat(double t)
    {
        t = Math.Clamp(t, 0, 1);
        double r = Math.Clamp(1.5 - Math.Abs(4 * t - 3), 0, 1);
        double g = Math.Clamp(1.5 - Math.Abs(4 * t - 2), 0, 1);
        double b = Math.Clamp(1.5 - Math.Abs(4 * t - 1), 0, 1);
        return Color.FromArgb((int)(r * 255), (int)(g * 255), (int)(b * 255));
    }
}
