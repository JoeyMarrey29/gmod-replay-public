namespace GmodDemo.Parser;

/// <summary>
/// The properties of one entity update, read in index order: the decoded delta (a run of a
/// list), merged on the fly over the baseline it was sent against (a delta value replaces the
/// baseline value of the same property). Nothing is copied, so an entity entering view does
/// not build a list of every property its class has.
/// </summary>
public readonly struct PropUpdates
{
    private readonly int _deltaStart;
    private readonly int _deltaEnd;

    public PropUpdates(
        List<(FlattenedProp Prop, PropValue Value)>? baseline,
        List<(FlattenedProp Prop, PropValue Value)> delta)
        : this(baseline, delta, 0, delta.Count)
    {
    }

    public PropUpdates(
        List<(FlattenedProp Prop, PropValue Value)>? baseline,
        List<(FlattenedProp Prop, PropValue Value)> delta,
        int deltaStart,
        int deltaCount)
    {
        Baseline = baseline;
        Delta = delta;
        _deltaStart = deltaStart;
        _deltaEnd = deltaStart + deltaCount;
    }

    public List<(FlattenedProp Prop, PropValue Value)>? Baseline { get; }

    /// <summary>The list holding the delta; the delta is <see cref="DeltaCount"/> entries of it.</summary>
    public List<(FlattenedProp Prop, PropValue Value)> Delta { get; }

    public int DeltaCount => _deltaEnd - _deltaStart;

    public Enumerator GetEnumerator() => new(Baseline, Delta, _deltaStart, _deltaEnd);

    /// <summary>The merged properties as a list of their own (the delta list itself when it is all of it).</summary>
    public List<(FlattenedProp Prop, PropValue Value)> ToList()
    {
        if (Baseline is null && _deltaStart == 0 && _deltaEnd == Delta.Count)
        {
            return Delta;
        }

        var merged = new List<(FlattenedProp Prop, PropValue Value)>((Baseline?.Count ?? 0) + DeltaCount);
        foreach (var update in this)
        {
            merged.Add(update);
        }

        return merged;
    }

    public struct Enumerator(
        List<(FlattenedProp Prop, PropValue Value)>? baseline,
        List<(FlattenedProp Prop, PropValue Value)> delta,
        int deltaStart,
        int deltaEnd)
    {
        private int _b;
        private int _d = deltaStart;

        public (FlattenedProp Prop, PropValue Value) Current { get; private set; }

        public bool MoveNext()
        {
            var baselineCount = baseline?.Count ?? 0;
            if (_d < deltaEnd && (_b >= baselineCount || delta[_d].Prop.Index <= baseline![_b].Prop.Index))
            {
                if (_b < baselineCount && baseline![_b].Prop.Index == delta[_d].Prop.Index)
                {
                    _b++;
                }

                Current = delta[_d++];
                return true;
            }

            if (_b < baselineCount)
            {
                Current = baseline![_b++];
                return true;
            }

            return false;
        }
    }
}
