namespace RynthV;

public static partial class Midi
{
    private sealed partial class SourceTrack
    {
        public void Append(Project project, MidiTime clock, Budget budget, HashSet<string> names, List<string> warnings)
        {
            var channels = new SortedDictionary<int, List<Note>>();
            int dangling = 0, zero = 0;
            foreach (var source in notes)
            {
                if (source.End == null) dangling++;
                long onset = clock.Scale(source.Start), end = clock.Scale(source.End ?? tick);
                if (end <= onset)
                {
                    zero++;
                    continue;
                }
                if (!channels.TryGetValue(source.Channel, out var channel))
                {
                    if (++budget.Channels > MaxChannels) throw new InvalidDataException($"拆分后超过 {MaxChannels} 个通道。");
                    channels.Add(source.Channel, channel = []);
                }
                var note = new Note { Onset = onset, Duration = end - onset, Pitch = source.Pitch };
                // Match lyrics before sorting chord tones. Only a note at the
                // exact source timestamp can consume a lyric event.
                if (lyrics.TryGetValue(source.Start, out var queue) && queue.TryDequeue(out var text))
                    note.Lyrics = text;
                channel.Add(note);
            }
            int unmatched = lyrics.Values.Sum(q => q.Count);
            var details = new List<string>();
            if (!ended) details.Add("缺少结束标记，使用最后一个事件作为音轨终点");
            if (dangling > 0) details.Add($"{dangling} 个未关闭的音符在音轨终点结束");
            if (unmatchedOff > 0) details.Add($"忽略 {unmatchedOff} 个未配对的音符关闭事件");
            if (zero > 0) details.Add($"忽略 {zero} 个没有正时长的音符");
            if (unmatched > 0) details.Add($"{unmatched} 项歌词没有匹配的音符，未导入");
            if (lossy) details.Add("含非 UTF-8 文本，无法识别的字符显示为 �");
            if (performance) details.Add("踏板、控制器、弯音及触后不转换为歌声参数");
            if (smpte) details.Add("忽略 SMPTE 播放起始偏移");
            if (details.Count > 0) warnings.Add($"音轨 {index}，{string.Join("，", details)}。");

            bool ports = channels.Keys.Any(id => id >= 16);
            foreach (var (id, channel) in channels)
            {
                string label = name.Length == 0 ? $"音轨 {index}" : name;
                if (channels.Count > 1)
                    label += ports ? $" · 端口 {id / 16 + 1} / 通道 {id % 16 + 1}" : $" · 通道 {id % 16 + 1}";
                var lanes = Split(channel, MaxVoices - project.Tracks.Count);
                for (int i = 0; i < lanes.Count; i++)
                {
                    string stem = lanes.Count > 1 ? $"{label} · 声部 {i + 1}" : label;
                    string unique = stem;
                    for (int suffix = 2; !names.Add(unique); suffix++) unique = $"{stem} ({suffix})";
                    // Keep absolute times in the main group so the piano roll
                    // edits every imported note directly, including leading rests.
                    project.Tracks.Add(new Track
                    {
                        Name = unique, DispOrder = project.Tracks.Count,
                        DispColor = Colors[project.Tracks.Count % Colors.Length],
                        MainGroup = new Group { Notes = lanes[i] }
                    });
                }
            }
        }

        private static readonly string[] Colors =
        [
            "ff7db235", "ff3e91c0", "ffcf4d5b", "ffdab93a", "ff6751cc", "ff2fb16a",
            "ffad4baf", "ffbf7555", "ff31aea6", "ff954dca", "ffbea04d", "ff4e73c3"
        ];

        private static List<List<Note>> Split(List<Note> channel, int available)
        {
            var lanes = new List<List<Note>>();
            var busy = new PriorityQueue<int, long>();
            var free = new SortedSet<int>();
            foreach (var note in channel.OrderBy(n => n.Onset).ThenBy(n => n.Pitch).ThenBy(n => n.Duration))
            {
                while (busy.TryPeek(out _, out long end) && end <= note.Onset)
                    free.Add(busy.Dequeue());
                int lane;
                if (free.Count != 0)
                {
                    lane = free.Min;
                    free.Remove(lane);
                }
                else
                {
                    if (lanes.Count >= available)
                        throw new InvalidDataException($"拆分重叠音符后超过 {MaxVoices} 条音轨。");
                    lane = lanes.Count;
                    lanes.Add([]);
                }
                lanes[lane].Add(note);
                busy.Enqueue(lane, note.Onset + note.Duration);
            }
            return lanes;
        }
    }
}
