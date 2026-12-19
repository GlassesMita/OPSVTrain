using System.Diagnostics;
using System.Globalization;
using RynthV;

internal static class StudioCommands
{
    public static object Retake(Project project, string path, string action, Dictionary<string, string> args)
    {
        static int Parse(string s) => int.Parse(s, NumberStyles.None);
        int track = Parse(args.GetValueOrDefault("--track", "0"));
        int group = Parse(args.GetValueOrDefault("--group", "0"));
        if (track >= project.Tracks.Count || project.Tracks[track].IsInstrumental)
            throw new ArgumentException("请选择有效的歌声轨道");
        var reference = project.Tracks[track].References().ElementAtOrDefault(group)
            ?? throw new ArgumentException("找不到指定的音符组实例");
        var notes = project.FindGroup(reference.GroupId)!.Notes;
        var selection = args.TryGetValue("--notes", out var ids)
            ? ids.Split(',').Select(Parse).Distinct().Select(i => i < notes.Count
                ? notes[i].Takes : throw new ArgumentException($"找不到音符 {i}")).ToArray()
            : [reference.Takes];
        var editor = new TakeEditing(selection);
        if (args.ContainsKey("--take") && action != "select") throw new ArgumentException("--take 仅用于 select");
        switch (action)
        {
            case "like" or "unlike": editor.SetLiked(action == "like"); break;
            case "prune": editor.Prune(); break;
            case "select":
                editor.Select(Parse(args.GetValueOrDefault("--take") ?? throw new ArgumentException("缺少 --take")));
                break;
            default:
                editor.Create(action switch
                {
                    "duration" => RetakeComponent.Duration, "pitch" => RetakeComponent.Pitch,
                    "timbre" => RetakeComponent.Timbre, "both" => RetakeComponent.PitchAndTimbre,
                    "all" => RetakeComponent.All, _ => throw new ArgumentException($"未知操作 {action}")
                });
                break;
        }
        Storage.Save(path, project);
        return new { action, track, group, state = editor.State, svp = path };
    }

    public static (AudioReport, object) Stream(Project project, RenderOptions options,
        string path, bool pcm, double seek, CancellationToken cancel)
    {
        if (!double.IsFinite(seek) || seek < 0 || seek > 600) throw new ArgumentException("--seek 超出范围");
        var clock = Stopwatch.StartNew();
        using var session = new LiveSession();
        session.Update(project, options, seek);
        var mix = new AudioMix(LiveSession.SampleRate, 2);
        int cursor = LiveSession.Frame(seek);
        var buffer = new float[2 * 480];
        long? firstBlock = null;
        int blocks = 0;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (session.Error is { } error) throw new InvalidDataException(error);
            int left = LiveSession.Frame(session.DurationSeconds) - cursor;
            if (left <= 0 && session.Progress == 1) break;
            if (left <= 0 || !session.TryRead(cursor, buffer)) { Thread.Sleep(3); continue; }
            int n = Math.Min(480, LiveSession.Frame(session.DurationSeconds) - cursor);
            if (n <= 0) continue;
            firstBlock ??= clock.ElapsedMilliseconds;
            blocks++;
            mix.Append(buffer.AsSpan(0, n * 2));
            cursor += n;
        }
        var (peak, rms) = mix.Write(path, pcm);
        return (new(path, mix.Rate, mix.Channels, mix.Frames, seek, (double)mix.Frames / mix.Rate,
            peak, rms, clock.ElapsedMilliseconds), new { first_block_ms = firstBlock, blocks, session.PhraseCount });
    }
}
