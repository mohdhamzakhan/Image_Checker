using System.Text.Json;
using Microsoft.ML;
using Microsoft.ML.Data;

namespace Noise_Checker;

// ════════════════════════════════════════════════════════════════════════════
//  ML.NET row types (public on purpose - ML.NET reads them by reflection)
// ════════════════════════════════════════════════════════════════════════════
public sealed class SoundRow
{
    public float[] Features { get; set; } = Array.Empty<float>();
    public bool Label { get; set; }
    public float Weight { get; set; } = 1f;
}

public sealed class SoundPred
{
    public float Probability { get; set; }
}

// ════════════════════════════════════════════════════════════════════════════
//  Model information saved next to the model (<model>.json)
// ════════════════════════════════════════════════════════════════════════════
public sealed class SoundModelInfo
{
    public SoundConfig Config { get; set; } = new();
    public string Created { get; set; } = "";
    public int OkClips { get; set; }
    public int NgClips { get; set; }
    public int FeatureCount { get; set; }

    /// <summary>Clip NG score at or above this = NG. Chosen from cross-validation.</summary>
    public float NgThreshold { get; set; } = 0.5f;

    // "Have I ever heard anything like this?" - statistics of the OK windows seen in training
    public double[] AnomalyMean { get; set; } = Array.Empty<double>();
    public double[] AnomalyStd { get; set; } = Array.Empty<double>();
    public double AnomalyP99 { get; set; }
    /// <summary>Anomaly (1.0 = as unusual as the most unusual normal sound) above this = unknown noise.</summary>
    public double AnomalyLimit { get; set; } = 1.5;

    public double AnomalyScore(float[] f)
    {
        int n = f.Length;
        if (AnomalyMean.Length != n) return 0;

        var z = new double[n];
        for (int i = 0; i < n; i++)
        {
            double sd = Math.Max(AnomalyStd[i], 0.02 * Math.Abs(AnomalyMean[i]) + 1e-3);
            z[i] = Math.Abs((f[i] - AnomalyMean[i]) / sd);
        }
        Array.Sort(z);
        int take = Math.Max(1, n / 10);
        double s = 0;
        for (int i = n - take; i < n; i++) s += z[i];
        return s / take;
    }
}

public static class SoundScoring
{
    public static SchemaDefinition MakeSchema(int featureCount)
    {
        var def = SchemaDefinition.Create(typeof(SoundRow));
        def["Features"].ColumnType = new VectorDataViewType(NumberDataViewType.Single, featureCount);
        return def;
    }

    /// <summary>NG probability (0..1) of every window.</summary>
    public static float[] Score(MLContext ml, ITransformer model, List<float[]> features, int featureCount)
    {
        if (features.Count == 0) return Array.Empty<float>();

        var rows = features.Select(f => new SoundRow { Features = f, Label = false, Weight = 1f });
        var data = ml.Data.LoadFromEnumerable(rows, MakeSchema(featureCount));
        var scored = model.Transform(data);
        return ml.Data.CreateEnumerable<SoundPred>(scored, reuseRowObject: false)
                      .Select(p => p.Probability)
                      .ToArray();
    }

    /// <summary>Clip score = average of the K highest window scores (a short click in one window still counts).</summary>
    public static float Aggregate(float[] windowScores, int k)
    {
        if (windowScores.Length == 0) return 0f;
        var sorted = windowScores.OrderByDescending(v => v).ToArray();
        int take = Math.Clamp(k, 1, sorted.Length);
        return sorted.Take(take).Average();
    }
}

// ════════════════════════════════════════════════════════════════════════════
//  RESULT + PREDICTOR (this is what the live UI will call later)
// ════════════════════════════════════════════════════════════════════════════
public sealed class SoundResult
{
    /// <summary>"NG" or "OK".</summary>
    public string Label { get; set; } = "OK";
    /// <summary>Clip NG score 0..1.</summary>
    public float NgScore { get; set; }
    /// <summary>1.0 = as unusual as the most unusual normal sound in training.</summary>
    public float Anomaly { get; set; }
    /// <summary>True when the sound looks unlike anything in the training data (treat as Review).</summary>
    public bool UnknownNoise { get; set; }
    public float[] WindowScores { get; set; } = Array.Empty<float>();
    public int PeakWindow { get; set; }
    public double PeakSecond { get; set; }
}

public sealed class SoundPredictor
{
    private readonly MLContext _ml = new(seed: 1);
    private readonly ITransformer _model;
    private readonly FeatureExtractor _fx;
    private readonly object _lock = new();

    public SoundModelInfo Info { get; }
    public string ModelPath { get; }

    public SoundPredictor(string modelZipPath)
    {
        ModelPath = modelZipPath;
        _model = _ml.Model.Load(modelZipPath, out _);

        string json = Path.ChangeExtension(modelZipPath, ".json");
        if (!File.Exists(json))
            throw new FileNotFoundException("Model info file not found next to the model.", json);

        Info = JsonSerializer.Deserialize<SoundModelInfo>(File.ReadAllText(json))
               ?? throw new InvalidOperationException("Model info file is empty or invalid.");
        _fx = new FeatureExtractor(Info.Config);
    }

    /// <summary>Samples must be mono float at Info.Config.SampleRate.</summary>
    public SoundResult PredictSamples(float[] mono)
    {
        lock (_lock)
        {
            var feats = _fx.ExtractWindows(mono);
            var win = SoundScoring.Score(_ml, _model, feats, _fx.FeatureCount);
            float score = SoundScoring.Aggregate(win, Info.Config.TopK);

            double worst = 0;
            foreach (var f in feats) worst = Math.Max(worst, Info.AnomalyScore(f));
            float anomaly = Info.AnomalyP99 > 0 ? (float)(worst / Info.AnomalyP99) : 0f;

            int peak = 0;
            for (int i = 1; i < win.Length; i++) if (win[i] > win[peak]) peak = i;

            return new SoundResult
            {
                Label = score >= Info.NgThreshold ? "NG" : "OK",
                NgScore = score,
                Anomaly = anomaly,
                UnknownNoise = anomaly > Info.AnomalyLimit,
                WindowScores = win,
                PeakWindow = peak,
                PeakSecond = peak * Info.Config.HopSeconds
            };
        }
    }

    public SoundResult PredictFile(string path) =>
        PredictSamples(AudioIO.LoadMono(path, Info.Config.SampleRate));
}
