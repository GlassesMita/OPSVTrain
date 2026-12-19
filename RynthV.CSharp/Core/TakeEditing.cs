namespace RynthV;

public sealed record TakeSelection(int Count, int? ActiveId, int[] CommonIds,
    int? PreviousId, int? NextId, bool? Liked, bool CanPrune)
{
    public IReadOnlySet<int> LikedIds { get; init; } = new HashSet<int>();
    public int PrunableLikes { get; init; }
}

/// <summary>One target per selected note, or the current group instance alone.</summary>
public sealed class TakeEditing
{
    private readonly TakeSet[] sets;

    public TakeEditing(IEnumerable<TakeSet> sets)
    {
        this.sets = sets.Distinct().ToArray();
        if (this.sets.Length == 0) throw new InvalidOperationException("请选择音符或当前组实例。");
        foreach (var set in this.sets) ProjectValidation.ValidateTakes(set);
    }

    public TakeSelection State
    {
        get
        {
            var counts = new Dictionary<int, (int Total, int Liked)>();
            int min = int.MaxValue, max = 0, liked = 0, prunableLikes = 0;
            bool canPrune = false;
            foreach (var set in sets)
            {
                min = Math.Min(min, set.ActiveTakeId);
                max = Math.Max(max, set.ActiveTakeId);
                foreach (var take in set.Takes)
                {
                    var count = counts.GetValueOrDefault(take.Id);
                    counts[take.Id] = (count.Total + 1, count.Liked + (take.Liked ? 1 : 0));
                    if (take.Id == set.ActiveTakeId)
                    {
                        if (take.Liked) liked++;
                    }
                    else if (take.Id != 0)
                    {
                        canPrune = true;
                        if (take.Liked) prunableLikes++;
                    }
                }
            }

            // For a mixed selection, step down from its highest active ID
            // or up from its lowest one. Only IDs on every target are usable.
            var common = counts.Where(pair => pair.Value.Total == sets.Length)
                .Select(pair => pair.Key).Order().ToArray();
            int? previous = null, next = null;
            foreach (int id in common)
            {
                if (id < max) previous = id;
                if (id > min) next ??= id;
            }
            return new(sets.Length, min == max ? min : null, common, previous, next,
                liked == 0 ? false : liked == sets.Length ? true : null, canPrune)
            {
                LikedIds = common.Where(id => counts[id].Liked == sets.Length).ToHashSet(),
                PrunableLikes = prunableLikes
            };
        }
    }

    public int Create(RetakeComponent component)
    {
        int highest = sets.Max(s => s.Takes.Max(t => t.Id));
        if (highest == int.MaxValue) throw new InvalidOperationException("重录采样编号已用尽。");
        int id = highest + 1;
        // Prepare all variants first. Each note retains the unmodified seeds
        // from its own active take, even when the selection has mixed IDs.
        var variants = sets.Select(s => s.Reroll(id, component)).ToArray();
        for (int i = 0; i < sets.Length; i++)
        {
            sets[i].Takes.Add(variants[i]);
            sets[i].ActiveTakeId = id;
        }
        return id;
    }

    public bool Select(int id)
    {
        if (sets.Any(s => !s.Takes.Any(t => t.Id == id)))
            throw new InvalidOperationException($"部分目标没有重录采样 {id}。");
        if (sets.All(s => s.ActiveTakeId == id)) return false;
        foreach (var set in sets) set.ActiveTakeId = id;
        return true;
    }

    public bool Step(int direction)
    {
        if (direction == 0) return false;
        int? id = direction < 0 ? State.PreviousId : State.NextId;
        return id.HasValue && Select(id.Value);
    }

    public bool SetLiked(bool liked)
    {
        var active = sets.Select(s => s.Active).ToArray();
        if (active.All(t => t.Liked == liked)) return false;
        foreach (var take in active) take.Liked = liked;
        return true;
    }

    public bool Prune()
    {
        bool changed = false;
        foreach (var set in sets)
        {
            int count = set.Takes.Count;
            set.RetainCurrent();
            changed |= set.Takes.Count != count;
        }
        return changed;
    }
}
