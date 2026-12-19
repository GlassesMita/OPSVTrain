namespace RynthV;

public sealed record Coverage(long Start, long End, long SampleStart, long SampleEnd, int SampleRate);
public sealed record PlanItem(int TrackIndex, string Track, string GroupId, string Reference, int NoteCount,
    bool Audible, double GainDecibel, double Pan, Coverage Coverage);
internal sealed record Owner(Track Track, Group Group, GroupRef Reference, PlanItem Item);

public static class Planner
{
    public static IReadOnlyList<PlanItem> Plan(Project project, int sampleRate = 48000) =>
        Owners(project, sampleRate).Select(o => o.Item).ToArray();

    internal static bool Audible(Track track, bool solo) =>
        !track.Mixer.Mute && (!solo || track.Mixer.Solo);

    internal static IEnumerable<Owner> Owners(Project project, int sampleRate)
    {
        bool solo = project.Tracks.Any(t => t.Mixer.Solo);
        var groups = project.Library.Concat(project.Tracks.Select(t => t.MainGroup)).ToDictionary(g => g.Uuid);
        for (int index = 0; index < project.Tracks.Count; index++)
        {
            var track = project.Tracks[index];
            if (track.IsInstrumental) continue;
            foreach (var reference in track.Groups.Prepend(track.MainRef))
            {
                var group = reference == track.MainRef ? track.MainGroup :
                    groups.TryGetValue(reference.GroupId, out var g) ? g :
                    throw new InvalidDataException($"找不到音符组 {reference.GroupId}");
                int count = 0;
                long last = 0;
                foreach (var note in group.Notes)
                {
                    if (note.Muted || reference.NoteRange(note) is not { } range) continue;
                    count++;
                    last = Math.Max(last, range.End);
                }
                if (count == 0) continue;
                // The reference bounds affect publication. Keep the entire group as neural context.
                long begin = reference.BlickAbsoluteBegin;
                long end = reference.BlickAbsoluteEnd < 0 ? last : reference.BlickAbsoluteEnd;
                var coverage = new Coverage(begin, end,
                    checked((long)Math.Floor(project.Time.Seconds(begin) * sampleRate)),
                    checked((long)Math.Ceiling(project.Time.Seconds(end) * sampleRate)), sampleRate);
                bool audible = Audible(track, solo) && !reference.Mute;
                var item = new PlanItem(index, track.Name, group.Uuid, reference.Uuid, count, audible,
                    track.Mixer.GainDecibel, track.Mixer.Pan, coverage);
                yield return new Owner(track, group, reference, item);
            }
        }
    }
}
