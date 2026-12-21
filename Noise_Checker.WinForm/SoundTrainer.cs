using System.Text;
using System.Text.Json;
using Microsoft.ML;

namespace Noise_Checker;

public sealed class Clip
{
    public string Path { get; set; } = "";
    public bool IsNg { get; set; }
    public float[] Samples { get; set; } = Array.Empty<float>();
}

public sealed class TrainResult
{
    public string ModelPath { get; set; } = "";
    public string Report { get; set; } = "";
    public float NgThreshold { get; set; }
}

/// <summary>
/// Dataset layout:   root\OK\*.wav   root\NG\*.wav   (sub-folders are fine, e.g. NG\squeal, NG\rattle)
/// Training:  sound -> windows -> features -> logistic regression (good for small data).
/// Testing:   cross-validation where ALL windows of a recording stay together,
///            so the score is honest (windows of one recording are almost identical).
/// </summary>
public sealed class SoundTrainer
{
    private static readonly string[] Extensions = { ".wav", ".mp3", ".m4a", ".aac", ".wma", ".flac", ".aiff" };

    private readonly SoundConfig _cfg;
    private readonly FeatureExtractor _fx;
    private readonly MLContext _ml = new(seed: 1);
    private readonly Action<string> _log;
    private readonly Random _rng = new(42);

    public SoundTrainer(SoundConfig cfg, Action<string>? log = null)
    {
        _cfg = cfg;
        _fx = new FeatureExtractor(cfg);
        _log = log ?? (_ => { });
    }

    // ─────────────────────────────────────────────────────────────────────
    public TrainResult Train(string datasetRoot, string outputDir)
    {
        var clips = LoadClips(datasetRoot);
        var ok = clips.Where(c => !c.IsNg).ToList();
        var ng = clips.Where(c => c.IsNg).ToList();
        if (ok.Count < 2 || ng.Count < 2)
            throw new InvalidOperationException(
                $"Need at least 2 clips in each of OK and NG (found OK={ok.Count}, NG={ng.Count}).");

        var report = new StringBuilder();
        report.AppendLine("NOISE MODEL TRAINING REPORT");
        report.AppendLine($"Created      : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        report.AppendLine($"Clips        : OK {ok.Count}, NG {ng.Count}");
        report.AppendLine($"Sound setup  : {_cfg.SampleRate} Hz, window {_cfg.WindowSeconds}s, hop {_cfg.HopSeconds}s, " +
                          $"{_fx.FeatureCount} features, {_cfg.AugmentCopies} augmented copies per training clip");
        report.AppendLine();

        // ── 1. honest test: cross-validation by recording ───────────────────
        float threshold = 0.5f;
        int folds = Math.Min(_cfg.CvFolds, Math.Min(ok.Count, ng.Count));
        var oof = new List<(Clip Clip, float Score)>();

        if (folds >= 2)
        {
            _log($"Cross-validation: {folds} folds ...");
            var foldOf = new Dictionary<Clip, int>();
            AssignFolds(ok, folds, foldOf);
            AssignFolds(ng, folds, foldOf);

            for (int f = 0; f < folds; f++)
            {
                _log($"   fold {f + 1}/{folds}");
                var train = clips.Where(c => foldOf[c] != f).ToList();
                var test = clips.Where(c => foldOf[c] == f).ToList();
                var (model, _, _) = Fit(train);
                foreach (var c in test) oof.Add((c, ClipScore(model, c.Samples)));
            }

            threshold = ChooseThreshold(oof, report);
        }
        else
        {
            report.AppendLine("Not enough clips for cross-validation (need at least 2 in each class). Using threshold 0.50.");
            report.AppendLine();
        }

        // ── 2. final model on everything ────────────────────────────────────
        _log("Training the final model on all clips ...");
        var (finalModel, schema, okFeatures) = Fit(clips);

        var info = new SoundModelInfo
        {
            Config = _cfg,
            Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            OkClips = ok.Count,
            NgClips = ng.Count,
            FeatureCount = _fx.FeatureCount,
            NgThreshold = threshold
        };
        FillAnomalyStats(info, okFeatures);

        Directory.CreateDirectory(outputDir);
        string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
        string modelPath = Path.Combine(outputDir, $"noise_model_{stamp}.zip");
        _ml.Model.Save(finalModel, schema, modelPath);
        File.WriteAllText(Path.ChangeExtension(modelPath, ".json"),
            JsonSerializer.Serialize(info, new JsonSerializerOptions { WriteIndented = true }));

        report.AppendLine($"Model saved  : {Path.GetFileName(modelPath)}  (NG threshold {threshold:F2})");
        File.WriteAllText(Path.ChangeExtension(modelPath, ".report.txt"), report.ToString());

        return new TrainResult { ModelPath = modelPath, Report = report.ToString(), NgThreshold = threshold };
    }

    // ─────────────────────────────────────────────────────────────────────
    private List<Clip> LoadClips(string root)
    {
        string? Find(string name) => Directory.GetDirectories(root)
            .FirstOrDefault(d => Path.GetFileName(d).Equals(name, StringComparison.OrdinalIgnoreCase));

        string? okDir = Find("OK"), ngDir = Find("NG");
        if (okDir == null || ngDir == null)
            throw new DirectoryNotFoundException($"'{root}' must contain folders named OK and NG.");

        var clips = new List<Clip>();
        foreach (var (dir, isNg) in new[] { (okDir, false), (ngDir, true) })
        {
            var files = Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories)
                .Where(f => Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(f => f).ToList();

            _log($"{(isNg ? "NG" : "OK")}: {files.Count} file(s)");
            foreach (var f in files)
            {
                try
                {
                    var samples = AudioIO.LoadMono(f, _cfg.SampleRate);
                    if (samples.Length < _cfg.SampleRate / 10)
                    {
                        _log($"   skipped (shorter than 0.1 s): {Path.GetFileName(f)}");
                        continue;
                    }
                    clips.Add(new Clip { Path = f, IsNg = isNg, Samples = samples });
                }
                catch (Exception ex)
                {
                    _log($"   skipped (cannot read) {Path.GetFileName(f)}: {ex.Message}");
                }
            }
        }
        return clips;
    }

    private void AssignFolds(List<Clip> list, int k, Dictionary<Clip, int> foldOf)
    {
        var shuffled = list.OrderBy(_ => _rng.Next()).ToList();
        for (int i = 0; i < shuffled.Count; i++) foldOf[shuffled[i]] = i % k;
    }

    // ─────────────────────────────────────────────────────────────────────
    private (ITransformer Model, DataViewSchema Schema, List<float[]> OkFeatures) Fit(List<Clip> train)
    {
        var rows = new List<SoundRow>();
        var okFeatures = new List<float[]>();

        foreach (var c in train)
        {
            foreach (var f in _fx.ExtractWindows(c.Samples))
            {
                rows.Add(new SoundRow { Features = f, Label = c.IsNg });
                if (!c.IsNg) okFeatures.Add(f);
            }
            for (int a = 0; a < _cfg.AugmentCopies; a++)
                foreach (var f in _fx.ExtractWindows(Augment(c.Samples)))
                    rows.Add(new SoundRow { Features = f, Label = c.IsNg });
        }

        int nPos = rows.Count(r => r.Label), nNeg = rows.Count - nPos;
        if (nPos == 0 || nNeg == 0)
            throw new InvalidOperationException("Training needs both OK and NG windows.");

        // balance the classes (few NG clips must count as much as many OK clips)
        float wPos = rows.Count / (2f * nPos), wNeg = rows.Count / (2f * nNeg);
        foreach (var r in rows) r.Weight = r.Label ? wPos : wNeg;

        var data = _ml.Data.LoadFromEnumerable(rows, SoundScoring.MakeSchema(_fx.FeatureCount));
        var pipeline = _ml.Transforms.NormalizeMeanVariance("Features", fixZero: false)
            .Append(_ml.BinaryClassification.Trainers.SdcaLogisticRegression(
                labelColumnName: "Label",
                featureColumnName: "Features",
                exampleWeightColumnName: "Weight",
                maximumNumberOfIterations: 200));

        var model = pipeline.Fit(data);
        return (model, data.Schema, okFeatures);
    }

    private float ClipScore(ITransformer model, float[] samples)
    {
        var win = SoundScoring.Score(_ml, model, _fx.ExtractWindows(samples), _fx.FeatureCount);
        return SoundScoring.Aggregate(win, _cfg.TopK);
    }

    /// <summary>Gain change +-3 dB and a little background noise (30-40 dB below the clip's own level).</summary>
    private float[] Augment(float[] x)
    {
        double gain = Math.Pow(10, (_rng.NextDouble() * 6 - 3) / 20);
        double energy = 0;
        for (int i = 0; i < x.Length; i++) energy += (double)x[i] * x[i];
        double rms = Math.Sqrt(energy / Math.Max(1, x.Length)) + 1e-9;
        double snrDb = 30 + _rng.NextDouble() * 10;
        double noiseStd = rms / Math.Pow(10, snrDb / 20);

        var y = new float[x.Length];
        for (int i = 0; i < x.Length; i++)
        {
            double u1 = 1.0 - _rng.NextDouble(), u2 = _rng.NextDouble();
            double gauss = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
            y[i] = (float)(gain * x[i] + gauss * noiseStd);
        }
        return y;
    }

    // ─────────────────────────────────────────────────────────────────────
    private float ChooseThreshold(List<(Clip Clip, float Score)> oof, StringBuilder report)
    {
        var okScores = oof.Where(o => !o.Clip.IsNg).Select(o => o.Score).ToArray();
        var ngScores = oof.Where(o => o.Clip.IsNg).Select(o => o.Score).ToArray();

        report.AppendLine("HONEST TEST (each clip was scored by a model that never saw it)");
        report.AppendLine($"{"threshold",10} {"NG recall",10} {"missed NG",10} {"false alarms",13} {"FA rate",8}");
        for (double t = 0.2; t <= 0.801; t += 0.1)
        {
            int miss = ngScores.Count(s => s < t), fa = okScores.Count(s => s >= t);
            report.AppendLine($"{t,10:F2} {1.0 - (double)miss / ngScores.Length,10:P0} {miss,10} " +
                              $"{fa,7}/{okScores.Length,-5} {(double)fa / okScores.Length,8:P0}");
        }
        report.AppendLine();

        // highest threshold that still catches MinNgRecall of the NG clips
        float chosen = 0.05f;
        bool found = false;
        for (int i = 95; i >= 5; i--)
        {
            double t = i / 100.0;
            double recall = 1.0 - (double)ngScores.Count(s => s < t) / ngScores.Length;
            if (recall >= _cfg.MinNgRecall) { chosen = (float)t; found = true; break; }
        }

        int missed = ngScores.Count(s => s < chosen), falseAlarms = okScores.Count(s => s >= chosen);
        if (found)
            report.AppendLine($"Chosen NG threshold {chosen:F2}: catches {1.0 - (double)missed / ngScores.Length:P0} of NG clips, " +
                              $"{falseAlarms} of {okScores.Length} OK clips would be false alarms.");
        else
            report.AppendLine($"WARNING: no threshold reaches NG recall {_cfg.MinNgRecall:P0}. Using {chosen:F2}. " +
                              "The NG and OK sounds overlap: record more OK/NG clips or check the NG labels.");
        report.AppendLine();

        report.AppendLine("NG clips with the LOWEST score (hardest to catch - listen to them, is the label right?):");
        foreach (var o in oof.Where(o => o.Clip.IsNg).OrderBy(o => o.Score).Take(8))
            report.AppendLine($"   {o.Score,6:P0}  {o.Clip.Path}");
        report.AppendLine("OK clips with the HIGHEST score (false alarms):");
        foreach (var o in oof.Where(o => !o.Clip.IsNg).OrderByDescending(o => o.Score).Take(8))
            report.AppendLine($"   {o.Score,6:P0}  {o.Clip.Path}");
        report.AppendLine();
        return chosen;
    }

    private static void FillAnomalyStats(SoundModelInfo info, List<float[]> okFeatures)
    {
        if (okFeatures.Count == 0) return;
        int n = okFeatures[0].Length;
        var mean = new double[n];
        var std = new double[n];

        foreach (var f in okFeatures)
            for (int i = 0; i < n; i++) mean[i] += f[i];
        for (int i = 0; i < n; i++) mean[i] /= okFeatures.Count;

        foreach (var f in okFeatures)
            for (int i = 0; i < n; i++) { double d = f[i] - mean[i]; std[i] += d * d; }
        for (int i = 0; i < n; i++) std[i] = Math.Sqrt(std[i] / okFeatures.Count);

        info.AnomalyMean = mean;
        info.AnomalyStd = std;

        var scores = okFeatures.Select(f => info.AnomalyScore(f)).OrderBy(v => v).ToArray();
        info.AnomalyP99 = scores[Math.Min(scores.Length - 1, (int)(scores.Length * 0.99))];
    }
}
