namespace MuwaniFrames.Core.Engine;

/// <summary>
/// Pure, testable DaVinci-style non-destructive multi-segment timeline editor state:
/// blade splits at playhead, non-destructive KEEP/CUT toggling, boundary nudging with
/// 0.25s minimum segment guards, last-kept-segment protection, and full undo history.
/// </summary>
public sealed class TimelineEditorState
{
    public const double MinSegmentDurationSeconds = 0.25;
    private const double MergeEpsilonSeconds = 1e-4;

    private readonly List<TimelineSegment> _segments = new();
    private readonly Stack<EditorSnapshot> _undoStack = new();

    public double ClipDurationSeconds { get; private set; }
    public double PlayheadSeconds { get; private set; }
    public int SelectedSegmentIndex { get; private set; }

    public IReadOnlyList<TimelineSegment> Segments => _segments;
    public bool CanUndo => _undoStack.Count > 0;
    public bool HasClip => ClipDurationSeconds > 0 && _segments.Count > 0;

    public TimelineEditorState()
    {
    }

    public TimelineEditorState(double clipDurationSeconds)
    {
        LoadClip(clipDurationSeconds);
    }

    public void LoadClip(double clipDurationSeconds)
    {
        _segments.Clear();
        _undoStack.Clear();

        ClipDurationSeconds = Math.Max(0, clipDurationSeconds);
        PlayheadSeconds = 0;
        SelectedSegmentIndex = 0;

        if (ClipDurationSeconds > 0)
        {
            _segments.Add(new TimelineSegment(0, ClipDurationSeconds, IsKept: true));
        }
    }

    public void SetPlayhead(double timeSeconds, bool syncSelection = true)
    {
        if (!HasClip)
        {
            PlayheadSeconds = 0;
            return;
        }

        PlayheadSeconds = Math.Clamp(timeSeconds, 0, ClipDurationSeconds);
        if (syncSelection)
        {
            int idx = FindSegmentIndexAt(PlayheadSeconds);
            if (idx >= 0)
            {
                SelectedSegmentIndex = idx;
            }
        }
    }

    public void NudgePlayhead(double deltaSeconds)
    {
        SetPlayhead(PlayheadSeconds + deltaSeconds, syncSelection: true);
    }

    public void SelectSegment(int segmentIndex)
    {
        if (segmentIndex >= 0 && segmentIndex < _segments.Count)
        {
            SelectedSegmentIndex = segmentIndex;
        }
    }

    public int FindSegmentIndexAt(double timeSeconds)
    {
        if (_segments.Count == 0)
        {
            return -1;
        }

        double t = Math.Clamp(timeSeconds, 0, ClipDurationSeconds);
        for (int i = 0; i < _segments.Count; i++)
        {
            var seg = _segments[i];
            bool isLast = i == _segments.Count - 1;
            if (t >= seg.StartSeconds - 1e-9 && (isLast ? t <= seg.EndSeconds + 1e-9 : t < seg.EndSeconds))
            {
                return i;
            }
        }

        return _segments.Count - 1;
    }

    /// <summary>
    /// Blade-splits the segment containing the current playhead into two contiguous segments.
    /// Rejects splits that would produce any segment shorter than 0.25s.
    /// </summary>
    public bool SplitAtPlayhead() => SplitAt(PlayheadSeconds);

    public bool SplitAt(double timeSeconds)
    {
        if (!HasClip)
        {
            return false;
        }

        double t = Math.Clamp(timeSeconds, 0, ClipDurationSeconds);
        int idx = FindSegmentIndexAt(t);
        if (idx < 0)
        {
            return false;
        }

        var seg = _segments[idx];
        double leftLen = t - seg.StartSeconds;
        double rightLen = seg.EndSeconds - t;
        if (leftLen < MinSegmentDurationSeconds - 1e-9 || rightLen < MinSegmentDurationSeconds - 1e-9)
        {
            return false;
        }

        PushUndoSnapshot();

        _segments[idx] = new TimelineSegment(seg.StartSeconds, t, seg.IsKept);
        _segments.Insert(idx + 1, new TimelineSegment(t, seg.EndSeconds, seg.IsKept));
        SelectedSegmentIndex = idx + 1;
        PlayheadSeconds = t;
        return true;
    }

    /// <summary>
    /// Non-destructively toggles a segment between KEEP and CUT.
    /// Guardrail: prevents cutting the final remaining kept segment.
    /// </summary>
    public bool ToggleCut(int segmentIndex)
    {
        if (segmentIndex < 0 || segmentIndex >= _segments.Count)
        {
            return false;
        }

        var seg = _segments[segmentIndex];
        if (seg.IsKept && _segments.Count(s => s.IsKept) <= 1)
        {
            return false;
        }

        PushUndoSnapshot();
        _segments[segmentIndex] = seg with { IsKept = !seg.IsKept };
        SelectedSegmentIndex = segmentIndex;
        return true;
    }

    public bool DeleteSelectedSegment()
    {
        if (!HasClip)
        {
            return false;
        }

        int idx = SelectedSegmentIndex >= 0 && SelectedSegmentIndex < _segments.Count
            ? SelectedSegmentIndex
            : FindSegmentIndexAt(PlayheadSeconds);

        return ToggleCut(idx);
    }

    /// <summary>
    /// Moves the shared boundary between segment[boundaryIndex] and segment[boundaryIndex + 1],
    /// clamped so both adjacent segments remain at least 0.25s long.
    /// </summary>
    public bool MoveBoundary(int boundaryIndex, double newTimeSeconds, bool recordUndo = true)
    {
        if (boundaryIndex < 0 || boundaryIndex >= _segments.Count - 1)
        {
            return false;
        }

        var left = _segments[boundaryIndex];
        var right = _segments[boundaryIndex + 1];

        double minTime = left.StartSeconds + MinSegmentDurationSeconds;
        double maxTime = right.EndSeconds - MinSegmentDurationSeconds;
        if (maxTime < minTime)
        {
            return false;
        }

        double clamped = Math.Clamp(newTimeSeconds, minTime, maxTime);
        if (Math.Abs(clamped - left.EndSeconds) < 1e-6)
        {
            return false;
        }

        if (recordUndo)
        {
            PushUndoSnapshot();
        }

        _segments[boundaryIndex] = left with { EndSeconds = clamped };
        _segments[boundaryIndex + 1] = right with { StartSeconds = clamped };
        return true;
    }

    /// <summary>
    /// Records an undo checkpoint explicitly (e.g. on MouseDown before a continuous boundary drag).
    /// </summary>
    public void PushUndoSnapshot()
    {
        if (!HasClip)
        {
            return;
        }

        _undoStack.Push(new EditorSnapshot(
            _segments.ToArray(),
            SelectedSegmentIndex,
            PlayheadSeconds));
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0)
        {
            return false;
        }

        var snap = _undoStack.Pop();
        _segments.Clear();
        _segments.AddRange(snap.Segments);
        SelectedSegmentIndex = Math.Clamp(snap.SelectedSegmentIndex, 0, Math.Max(0, _segments.Count - 1));
        PlayheadSeconds = Math.Clamp(snap.PlayheadSeconds, 0, ClipDurationSeconds);
        return true;
    }

    public void ResetCuts()
    {
        if (!HasClip)
        {
            return;
        }

        bool alreadyClean = _segments.Count == 1 && _segments[0].IsKept;
        if (alreadyClean)
        {
            return;
        }

        PushUndoSnapshot();
        _segments.Clear();
        _segments.Add(new TimelineSegment(0, ClipDurationSeconds, IsKept: true));
        SelectedSegmentIndex = 0;
    }

    /// <summary>
    /// Returns ordered kept time ranges. When mergeAdjacentKept is true (default for rendering),
    /// contiguous KEEP segments are merged so splits without an intervening CUT stay seamless.
    /// </summary>
    public IReadOnlyList<TimeRange> GetKeptSegments(bool mergeAdjacentKept = true)
    {
        var kept = new List<TimeRange>();
        foreach (var seg in _segments)
        {
            if (!seg.IsKept || seg.DurationSeconds <= 0)
            {
                continue;
            }

            var range = seg.ToTimeRange();
            if (mergeAdjacentKept && kept.Count > 0 &&
                Math.Abs(kept[^1].EndSeconds - range.StartSeconds) <= MergeEpsilonSeconds)
            {
                kept[^1] = new TimeRange(kept[^1].Start, range.End);
            }
            else
            {
                kept.Add(range);
            }
        }

        return kept;
    }

    public TimeSpan TotalKeptDuration =>
        TimeSpan.FromSeconds(_segments.Where(s => s.IsKept).Sum(s => s.DurationSeconds));

    public int KeptSegmentCount => GetKeptSegments(mergeAdjacentKept: true).Count;

    private sealed record EditorSnapshot(
        TimelineSegment[] Segments,
        int SelectedSegmentIndex,
        double PlayheadSeconds);
}
