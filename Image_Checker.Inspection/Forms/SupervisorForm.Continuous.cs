using Image_Checker.Inspection.Models;
using Image_Checker.Inspection.Services;
using Image_Checker.Utils;

namespace Image_Checker.Inspection.Forms;

// REPLACES the earlier SupervisorForm.Continuous.cs   ->   Image_Checker.Inspection\Forms\SupervisorForm.Continuous.cs
//
// ══════════════════════════════════════════════════════════════════════════════
//  EDITS in your existing files (6 small ones)
// ══════════════════════════════════════════════════════════════════════════════
//  SupervisorForm.cs
//   1. class line:
//        public sealed class SupervisorForm : Form
//      ->public sealed partial class SupervisorForm : Form
//
//   2. BuildHeader():   chkAuto.Text = "Auto capture";
//                  ->   chkAuto.Text = "Continuous prediction";
//
//   3. BuildHeader(), inside  chkAuto.CheckedChanged += (_, _) => { ... }   add as the FIRST line:
//        ResetContinuous();
//
//   4. OnTick():        AutoDetect(frame);
//                  ->   ContinuousTick(frame);
//      (AutoDetect stays in the file, it is just no longer called.)
//
//   5. UpdateInstruction(): replace the  lblInstruction.Text = _awaitingDecision ? ... : ...;  statement with:
//        lblInstruction.Text = _awaitingDecision
//            ? $"Step {_step + 1} of {n} ({s.Name}) is not OK: retake with SPACE, or Override / Reject."
//            : chkAuto.Checked
//                ? (Pending
//                    ? $"Step {_step + 1} of {n} ({s.Name}) recorded {_results[_step]?.Text}. Show the next side - it is recorded automatically."
//                    : $"Step {_step + 1} of {n}: {s.Name} - show this side to the camera. It is checked automatically.")
//                : $"Step {_step + 1} of {n}: {s.Name} - show this side to the camera, then press SPACE.";
//
//  StepInspector.cs
//   6. class line:
//        public sealed class StepInspector : IDisposable
//      ->public sealed partial class StepInspector : IDisposable
// ══════════════════════════════════════════════════════════════════════════════

/// <summary>
/// CONTINUOUS PREDICTION (the engine behind the "Continuous prediction" tick box, your chkAuto).
///
///  * The camera is looked at 4 times a second; the model of the CURRENT step scores every look.
///  * Looks taken while the part is moving are shown but not counted.
///  * 4 of the last 6 still looks OK  -> the position is OK and the next position starts by itself.
///  * 4 of the last 6 still looks NG  -> the NG is stored (not final yet). The inspector does NOT wait.
///  * When a different side then settles in front of the camera, the NG is recorded as final (MoveOn)
///    and the next position is checked.
///  * Product gone for PartIdleMs -> the part is closed; positions never reached = NOT_INSPECTED.
///  * A new part starts by itself (serial is generated) when a product appears.
/// </summary>
public sealed partial class SupervisorForm
{
    /// <summary>All tuning values are here (see ContinuousOptions for what each one does).</summary>
    private static readonly ContinuousOptions Opt = new();

    /// <summary>Still looks of a different side needed before a waiting NG is recorded and the next position starts.</summary>
    private const int MoveOnLooks = 2;

    private readonly StepTracker _tracker = new(Opt);
    private bool _probing;
    private DateTime _lastProbeAt = DateTime.MinValue;
    private byte[]? _lastProbeThumb, _commitThumb;
    private string _trackKey = "";
    private int _moveOnLooks;
    private bool _absentByThumb, _absentByProbe;

    /// <summary>Called when the tick box changes: forget everything that was being counted.</summary>
    private void ResetContinuous()
    {
        _tracker.Reset();
        _lastProbeThumb = null;
        _trackKey = "";
        _prevThumb = null;
        _sawMotion = false;
        _stillSince = DateTime.MinValue;
        _moveOnLooks = 0;
        _absentByThumb = _absentByProbe = false;
        _absentSince = DateTime.MinValue;
    }

    // ══════════════════════════════════════════════════════════════
    //  Called by the 40 ms timer with the newest camera picture
    // ══════════════════════════════════════════════════════════════
    private void ContinuousTick(Bitmap frame)
    {
        if (!chkAuto.Checked) { _lastProbeThumb = null; return; }
        if (_recipe == null || _busy || _probing || _recipe.Steps.Count == 0) return;
        if ((DateTime.UtcNow - _lastProbeAt).TotalMilliseconds < Opt.ProbeIntervalMs) return;

        int count = _recipe.Steps.Count;
        bool pending = Pending;                                   // current position holds an NG / CHECK that is not final yet
        int stepIdx = _partActive ? Math.Min(_step, count - 1) : 0;

        // while an NG waits to be recorded, the NEXT position's model is the one that notices "a new side has arrived"
        int probeIdx = pending && stepIdx + 1 < count ? stepIdx + 1 : stepIdx;

        // a new part, a new position or a changed state starts a fresh count
        int attempt = _partActive && stepIdx < _attempts.Length ? _attempts[stepIdx] : 0;
        string key = $"{_partActive}|{_serial}|{stepIdx}|{attempt}|{pending}";
        if (key != _trackKey)
        {
            _trackKey = key;
            _tracker.Reset();
            _lastProbeThumb = null;
            _moveOnLooks = 0;
        }

        var step = _recipe.Steps[probeIdx];
        if (!_inspector.HasStep(step.Number))
        {
            SetAuto($"{step.Title}: no trained model - train it in Setup");
            return;
        }

        _lastProbeAt = DateTime.UtcNow;

        var thumb = MakeThumb(frame);
        double motion = _lastProbeThumb == null ? 0 : MeanDiff(thumb, _lastProbeThumb);
        _lastProbeThumb = thumb;
        double changed = _commitThumb == null ? 99 : MeanDiff(thumb, _commitThumb);
        bool still = motion <= Opt.MoveLimit;

        // OPTIONAL safety: if 'Learn empty view' was pressed, an empty camera view is never judged
        _absentByThumb = _emptyThumb != null && MeanDiff(thumb, _emptyThumb) <= PresentThreshold;
        bool partAtStart = _partActive;
        UpdateAbsence();
        if (_partActive != partAtStart) return;                   // the part was just closed

        if (_absentByThumb)
        {
            _tracker.Reset();
            _moveOnLooks = 0;
            SetAuto($"{_recipe.Steps[stepIdx].Name}: nothing in front of the camera");
            return;
        }

        // the preview owns 'frame'; the model works on its own copy
        var copy = new Bitmap(frame);
        _ = ProbeAsync(step, copy, motion, still, changed, key, pending, partAtStart);
    }

    /// <summary>Product absent (empty view or "NoPart") for PartIdleMs -> the part is closed.</summary>
    private void UpdateAbsence()
    {
        bool absent = _absentByThumb || _absentByProbe;
        if (!absent) { _absentSince = DateTime.MinValue; return; }

        if (_absentSince == DateTime.MinValue) _absentSince = DateTime.UtcNow;
        if (_partActive && (DateTime.UtcNow - _absentSince).TotalMilliseconds >= PartIdleMs)
        {
            _absentSince = DateTime.MinValue;
            _absentByThumb = _absentByProbe = false;
            FinishPart(false, "part removed from the camera");
        }
    }

    private async Task ProbeAsync(StepConfig step, Bitmap frame, double motion, bool still,
                                  double changed, string key, bool pending, bool partAtStart)
    {
        _probing = true;
        StepProbe probe;
        try
        {
            probe = await Task.Run(() => _inspector.Probe(step, frame));
        }
        catch (Exception ex)
        {
            frame.Dispose();
            _probing = false;
            SetAuto("live check error: " + ex.Message);
            return;
        }
        _probing = false;

        // the step or the part changed while the model was working: this look belongs to the past
        if (IsDisposed || _recipe == null || key != _trackKey)
        {
            frame.Dispose();
            return;
        }

        if (probe.Kind == ProbeKind.Error)
        {
            frame.Dispose();
            SetAuto("live check error: " + probe.Note);
            return;
        }

        _absentByProbe = probe.Kind == ProbeKind.NoPart;
        UpdateAbsence();
        if (_partActive != partAtStart) { frame.Dispose(); return; }   // closed just now

        // ── an NG is waiting: watch for the next side ──────────────────
        if (pending)
        {
            frame.Dispose();
            if (!Pending) return;

            bool moved = still && changed > Opt.ChangeLimit && probe.Kind != ProbeKind.NoPart;
            _moveOnLooks = moved ? _moveOnLooks + 1 : 0;

            SetAuto($"{_recipe.Steps[_step].Name} recorded {_results[_step]?.Text} - show the next side" +
                    $"   |   motion {motion:0.0}   change {Math.Min(changed, 99):0}" + (still ? "" : "   MOVING"));

            if (_moveOnLooks >= MoveOnLooks)
            {
                _moveOnLooks = 0;
                MoveOn("operator moved to the next position");   // records the NG as final and starts the next position
            }
            return;
        }

        if (!still)
        {
            // the part is being turned: show what the model thinks, but count nothing
            frame.Dispose();
            _tracker.Reset();
            ShowLive(step, probe, motion, changed, false);
            return;
        }

        _tracker.Add(probe, frame);                  // the tracker owns the picture now
        ShowLive(step, probe, motion, changed, true);

        // nothing is accepted until a different side is in front of the camera
        bool sceneChanged = changed > Opt.ChangeLimit;
        var decision = _tracker.Evaluate(
            sceneChanged,                            // OK allowed
            sceneChanged && !_awaitingDecision,      // NG allowed
            out var chosen, out var chosenFrame, out var note);

        if (decision == TrackDecision.None) return;
        await CommitAsync(step, chosen!, chosenFrame!, note);
    }

    private async Task CommitAsync(StepConfig step, StepProbe probe, Bitmap frame, string note)
    {
        if (_recipe == null) { frame.Dispose(); return; }

        if (!_partActive)
        {
            if (txtSerial.Text.Trim().Length == 0)
                txtSerial.Text = "AUTO-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");   // no scanner: make a serial
            if (!StartPart(false)) { frame.Dispose(); return; }
        }

        _busy = true;
        UpdateButtons();
        lblVerdict.Text = "CHECKING...";
        lblVerdict.BackColor = Ui.Grey;

        string dir = Path.Combine(RecipeStore.ResultsDir(_recipe.Name), "images",
            DateTime.Now.ToString("yyyyMMdd"), PathUtils.SanitizeFileName(_serial));
        string stamp = DateTime.Now.ToString("HHmmssfff");
        _commitThumb = MakeThumb(frame);

        StepResult result;
        try { result = await Task.Run(() => _inspector.Commit(step, frame, probe, dir, stamp, note)); }
        finally { frame.Dispose(); }

        _busy = false;
        if (IsDisposed) return;
        ApplyResult(step, result);                   // logs, sound; OK -> next position, NG -> waits for MoveOn
        UpdateButtons();
    }

    // ══════════════════════════════════════════════════════════════
    //  Live read-out (shown next to the "Continuous prediction" box)
    // ══════════════════════════════════════════════════════════════
    private void ShowLive(StepConfig step, StepProbe p, double motion, double changed, bool still)
    {
        string now = p.Kind switch
        {
            ProbeKind.Ok => $"OK {1f - p.NgScore:P0}",
            ProbeKind.Ng => $"NG {p.NgScore:P0}",
            ProbeKind.NoPart => "no part in the box",
            ProbeKind.Unsure => "not sure" + (string.IsNullOrEmpty(p.Note) ? "" : " (" + Shorten(p.Note, 30) + ")"),
            _ => "error"
        };

        SetAuto($"{step.Name}: {now}   |   OK {_tracker.OkCount} / NG {_tracker.NgCount} of {_tracker.Count}" +
                $"   |   motion {motion:0.0}   change {Math.Min(changed, 99):0}" +
                (still ? "" : "   MOVING"));
    }

    private static string Shorten(string s, int n) => s.Length <= n ? s : s.Substring(0, n);
}