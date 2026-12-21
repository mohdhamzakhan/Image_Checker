using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using Image_Checker.Inspection.Models;
using Image_Checker.Services;

namespace Image_Checker.Inspection.Services;

// NEW FILE -> Image_Checker.Inspection\Services\StepInspector.Continuous.cs
// Needs ONE edit in StepInspector.cs:   public sealed class StepInspector   ->   public sealed partial class StepInspector

public sealed partial class StepInspector
{
    /// <summary>
    /// Light-weight look for continuous prediction: crops the step's area in memory, scores it and returns.
    /// Nothing is saved to the results folder and nothing is logged (Check() does that for accepted sides only).
    /// </summary>
    public StepProbe Probe(StepConfig step, Bitmap frame)
    {
        var sw = Stopwatch.StartNew();
        var p = new StepProbe { StepNumber = step.Number };

        try
        {
            if (!_loaded.TryGetValue(step.Number, out var m))
                throw new InvalidOperationException("No model loaded for this step.");

            using var crop = ExplainImaging.CropToRoi(frame, step.Roi);
            string tmp = Path.Combine(Path.GetTempPath(), $"probe_{Environment.ProcessId}_{step.Number}.png");

            ScoreResult s;
            lock (m.Gate)
            {
                crop.Save(tmp, ImageFormat.Png);          // the same PNG route Check() uses, so scores are identical
                s = m.Predictor.PredictScores(tmp);
            }

            int ngIdx = s.ClassNames == null
                ? -1
                : Array.FindIndex(s.ClassNames, n => n.Equals("NG", StringComparison.OrdinalIgnoreCase));
            float top = s.Scores.Length == 0 ? 0f : s.Scores.Max();
            bool labelNg = s.PredictedLabel.Equals("NG", StringComparison.OrdinalIgnoreCase);

            bool ng;
            float ngScore;
            if (ngIdx >= 0 && ngIdx < s.Scores.Length)
            {
                ngScore = s.Scores[ngIdx];
                ng = ngScore >= m.NgThreshold;
            }
            else
            {
                ngScore = labelNg ? top : 1f - top;
                ng = labelNg;
            }

            int topIdx = Array.IndexOf(s.Scores, top);
            string topName = s.ClassNames != null && topIdx >= 0 && topIdx < s.ClassNames.Length
                ? s.ClassNames[topIdx]
                : s.PredictedLabel;
            bool noPart = topName.Equals("NoPart", StringComparison.OrdinalIgnoreCase);

            p.NgScore = ngScore;
            p.Threshold = m.NgThreshold;
            p.TopName = topName;
            p.TopScore = top;

            // an empty box is never judged: "no part" wins over a low NG score
            p.Kind = noPart ? ProbeKind.NoPart
                   : ng ? ProbeKind.Ng
                   : s.IsOutOfDistribution ? ProbeKind.Unsure
                   : ProbeKind.Ok;
            if (p.Kind == ProbeKind.Unsure) p.Note = s.OodReason ?? "";
        }
        catch (Exception ex)
        {
            p.Kind = ProbeKind.Error;
            p.Note = ex.Message;
        }

        p.Ms = sw.Elapsed.TotalMilliseconds;
        return p;
    }

    /// <summary>
    /// Turns an accepted probe into the normal StepResult: saves the full picture and the crop,
    /// exactly like Check(), but does NOT score again (the decision was already made from several looks).
    /// </summary>
    public StepResult Commit(StepConfig step, Bitmap frame, StepProbe probe, string saveDir, string stamp, string note)
    {
        var sw = Stopwatch.StartNew();
        var result = new StepResult { StepNumber = step.Number, StepName = step.Name };

        try
        {
            Directory.CreateDirectory(saveDir);
            string baseName = $"S{step.Number}_{stamp}";
            result.FullImagePath = Path.Combine(saveDir, baseName + "_full.jpg");
            result.CropImagePath = Path.Combine(saveDir, baseName + "_crop.png");

            frame.Save(result.FullImagePath, ImageFormat.Jpeg);
            var crop = ExplainImaging.CropToRoi(frame, step.Roi);
            crop.Save(result.CropImagePath, ImageFormat.Png);
            result.Crop = crop;

            result.NgScore = probe.NgScore;
            result.Threshold = probe.Threshold;
            result.Verdict = probe.Kind == ProbeKind.Ng ? StepVerdict.Ng : StepVerdict.Ok;
            result.Detail = $"NG score {probe.NgScore:P1} (NG limit {probe.Threshold:P0}). {note}";
        }
        catch (Exception ex)
        {
            result.Verdict = StepVerdict.Error;
            result.Detail = ex.Message;
        }

        result.Ms = sw.Elapsed.TotalMilliseconds;
        return result;
    }
}
