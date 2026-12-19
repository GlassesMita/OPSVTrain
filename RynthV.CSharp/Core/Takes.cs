using System.Text.Json.Serialization;

namespace RynthV;

public sealed class Take : SvpObject
{
    [JsonRequired] public int Id { get; set; }
    [JsonRequired] public uint SeedDuration { get; set; }
    [JsonRequired] public uint SeedPitch { get; set; }
    [JsonRequired] public uint SeedTimbre { get; set; }
    [JsonRequired] public bool Liked { get; set; }

    internal Take Copy()
    {
        var take = (Take)MemberwiseClone();
        take.Extra = Extra == null ? null : new(Extra);
        return take;
    }
}

[Flags]
public enum RetakeComponent { Duration = 1, Pitch = 2, Timbre = 4, PitchAndTimbre = 6, All = 7 }

public sealed class TakeSet : SvpObject
{
    [JsonRequired] public int ActiveTakeId { get; set; }
    [JsonRequired] public List<Take> Takes { get; set; } = [new()];
    [JsonIgnore] public Take Active => Takes.First(t => t.Id == ActiveTakeId);

    internal TakeSet Copy() => new()
    {
        ActiveTakeId = ActiveTakeId, Takes = Takes.Select(t => t.Copy()).ToList(),
        Extra = Extra == null ? null : new(Extra)
    };

    public void Select(int id)
    {
        if (!Takes.Any(t => t.Id == id)) throw new ArgumentOutOfRangeException(nameof(id));
        ActiveTakeId = id;
    }

    public void Append(int id, RetakeComponent component)
    {
        var take = Reroll(id, component);
        Takes.Add(take);
        ActiveTakeId = id;
    }

    internal Take Reroll(int id, RetakeComponent component)
    {
        if (id <= 0 || Takes.Any(t => t.Id == id)) throw new ArgumentOutOfRangeException(nameof(id));
        if (component == 0 || (component & ~RetakeComponent.All) != 0)
            throw new ArgumentOutOfRangeException(nameof(component));
        var take = Active.Copy();
        take.Id = id;
        take.Liked = false;
        if (component.HasFlag(RetakeComponent.Duration)) take.SeedDuration = Fresh(take.SeedDuration);
        if (component.HasFlag(RetakeComponent.Pitch)) take.SeedPitch = Fresh(take.SeedPitch);
        if (component.HasFlag(RetakeComponent.Timbre)) take.SeedTimbre = Fresh(take.SeedTimbre);
        return take;
    }

    public void RetainCurrent() => Takes.RemoveAll(t => t.Id != 0 && t.Id != ActiveTakeId);

    private static uint Fresh(uint previous)
    {
        uint value;
        do value = (uint)Random.Shared.NextInt64(1, 1L << 32);
        while (value == previous);
        return value;
    }
}
