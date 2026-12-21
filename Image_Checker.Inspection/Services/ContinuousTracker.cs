using System.Drawing;

namespace Image_Checker.Inspection.Services;

// NEW FILE -> Image_Checker.Inspection\Services\ContinuousTracker.cs
//
// The "voting" logic of continuous prediction. It never touches the camera or the screen:
// it receives one probe per camera look and says when a side can be accepted as OK or NG.

public enum ProbeKind { Ok, Ng, NoPart, Unsure, Error }

public enum TrackDecision { None, Ok, Ng }

/// <summary>What the model said about ONE camera look at ONE step (nothing is saved or logged for a probe).</summary>
public sealed class StepProbe
{
    public int StepNumber { get; set; }
    public ProbeKind Kind { get; set; }
    public float NgScore { get; set; }
    public float Threshold { get; set; } = 0.5f;
    public string TopName { get; set; } = "";
    public float TopScore { get; set; }
    /// <summary>Why the model was not sure, or the error text.</summary>
    public string Note { get; set; } = "";
    public double Ms { get; set; }
}

/// <summary>All the numbers you may want to tune. Defaults suit a fixed USB camera and a part held by hand.</summary>
public sealed class ContinuousOptions
{
    /// <summary>The camera is looked at (and scored) this often.</summary>
    public int ProbeIntervalMs { get; set; } = 250;

    /// <summary>Only the last N still looks are counted.</summary>
    public int Window { get; set; } = 6;

    /// <summary>OK is accepted when this many of the last looks said OK ...</summary>
    public int AcceptOk { get; set; } = 4;

    /// <summary>... and no more than this many said NG.</summary>
    public int MaxNgInOkWindow { get; set; } = 1;

    /// <summary>NG is accepted when this many of the last looks said NG.</summary>
    public int AcceptNg { get; set; } = 4;

    /// <summary>Picture change between two looks (0-255 grey levels) above this = the part is being moved: nothing is counted.</summary>
    public double MoveLimit { get; set; } = 6;

    /// <summary>
    /// Picture change compared with the last ACCEPTED side above this = a different side is now in front of the camera.
    /// Nothing is accepted before that, so the old side is never judged again by the next step's model.
    /// Lower it if the sides of your part look alike.
    /// </summary>
    public double ChangeLimit { get; set; } = 6;
}

/// <summary>Counts the recent looks of the current step and decides.</summary>
public sealed class StepTracker
{
    private sealed class Held
    {
        public StepProbe Probe = null!;
        public Bitmap Frame = null!;
    }

    private readonly ContinuousOptions _o;
    private readonly Queue<ProbeKind> _kinds = new();
    private Held? _bestOk, _bestNg;

    public StepTracker(ContinuousOptions options) => _o = options;

    public int Count => _kinds.Count;
    public int OkCount => _kinds.Count(k => k == ProbeKind.Ok);
    public int NgCount => _kinds.Count(k => k == ProbeKind.Ng);

    public void Reset()
    {
        _kinds.Clear();
        DropOk();
        DropNg();
    }

    private void DropOk() { _bestOk?.Frame.Dispose(); _bestOk = null; }
    private void DropNg() { _bestNg?.Frame.Dispose(); _bestNg = null; }

    /// <summary>Takes ownership of <paramref name="frame"/> (the full camera picture of this look).</summary>
    public void Add(StepProbe probe, Bitmap frame)
    {
        _kinds.Enqueue(probe.Kind);
        while (_kinds.Count > _o.Window) _kinds.Dequeue();

        // keep the clearest picture seen so far: the most-OK one for OK, the most-NG one for NG
        if (probe.Kind == ProbeKind.Ok && (_bestOk == null || probe.NgScore < _bestOk.Probe.NgScore))
        {
            DropOk();
            _bestOk = new Held { Probe = probe, Frame = frame };
            return;
        }
        if (probe.Kind == ProbeKind.Ng && (_bestNg == null || probe.NgScore > _bestNg.Probe.NgScore))
        {
            DropNg();
            _bestNg = new Held { Probe = probe, Frame = frame };
            return;
        }
        frame.Dispose();
    }

    /// <summary>
    /// When a decision is reached, <paramref name="frame"/> is the picture that represents it:
    /// the caller owns it and must dispose it.
    /// </summary>
    public TrackDecision Evaluate(bool allowOk, bool allowNg,
                                  out StepProbe? probe, out Bitmap? frame, out string note)
    {
        probe = null;
        frame = null;
        note = "";

        int ok = OkCount, ng = NgCount, n = Count;

        if (allowOk && _bestOk != null && ok >= _o.AcceptOk && ng <= _o.MaxNgInOkWindow)
        {
            probe = _bestOk.Probe;
            frame = _bestOk.Frame;
            _bestOk = null;
            note = $"continuous: {ok} of the last {n} looks OK";
            _kinds.Clear();
            DropNg();
            return TrackDecision.Ok;
        }

        if (allowNg && _bestNg != null && ng >= _o.AcceptNg)
        {
            probe = _bestNg.Probe;
            frame = _bestNg.Frame;
            _bestNg = null;
            note = $"continuous: {ng} of the last {n} looks NG";
            _kinds.Clear();
            DropOk();
            return TrackDecision.Ng;
        }

        return TrackDecision.None;
    }
}
