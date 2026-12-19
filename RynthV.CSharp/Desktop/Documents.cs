using Microsoft.Win32;
using System.IO;
using System.Windows;

namespace RynthV.Desktop;

public partial class MainWindow
{
    private sealed record Snapshot(string Data, int Track, int Group);
    private readonly List<Snapshot> undo = [];
    private readonly List<Snapshot> redo = [];
    private string content = "";
    private string? saved;
    private string? path;

    private void SetDocument(Project next, string? file, bool imported = false)
    {
        if (next.Tracks.Count == 0) next.Tracks.Add(new Track());
        string serialized = Storage.Serialize(next);
        ResetTransport();
        content = serialized;
        saved = imported ? null : content;
        path = file;
        project = next;
        selectedTrack = Math.Max(0, next.Tracks.FindIndex(t => !t.IsInstrumental &&
            (t.MainGroup.Notes.Count > 0 || t.Groups.Count > 0)));
        undo.Clear();
        redo.Clear();
        BindTrack();
        UpdateDocument();
        InvalidatePreview();
        Status.Text = file == null ? "新工程" : $"已打开 {Path.GetFileName(file)}";
    }

    private void UpdateDocument()
    {
        string name = path == null ? "未命名工程" : Path.GetFileName(path);
        FileLabel.Text = content == saved ? name : $"{name}  •";
        FileLabel.ToolTip = path;
        Title = $"{FileLabel.Text}   —   RynthV";
        UndoButton.IsEnabled = UndoItem.IsEnabled = undo.Count > 0;
        RedoButton.IsEnabled = RedoItem.IsEnabled = redo.Count > 0;
        int notes = project.Tracks.Select(t => t.MainGroup).Concat(project.Library).Sum(g => g.Notes.Count);
        int groups = project.Tracks.Sum(t => t.Groups.Count);
        SummaryLabel.Text = $"{notes} 个音符   ·   {groups} 个引用组";
    }

    private static void Push(List<Snapshot> history, Snapshot snapshot)
    {
        history.Add(snapshot);
        while (history.Count > 1 && (history.Count > 100 || history.Sum(x => (long)x.Data.Length) > 32 * 1024 * 1024))
            history.RemoveAt(0);
    }

    // Roll sends a single edit notification after a drag. Save the previous
    // document so all notes and their extension data travel through undo together.
    private void RecordEdit(int? previousTrack = null)
    {
        string data;
        try { data = Storage.Serialize(project); }
        catch (Exception ex)
        {
            project = Storage.Parse(content);
            selectedTrack = previousTrack ?? selectedTrack;
            BindTrack(Roll.GroupIndex);
            Error(ex);
            return;
        }
        if (content == data) return;
        Push(undo, new Snapshot(content, previousTrack ?? selectedTrack, Roll.GroupIndex));
        redo.Clear();
        content = data;
        if (previousTrack.HasValue) BindTrack();
        else
        {
            Roll.Refresh();
            PopulateTracks();
            ShowFields();
        }
        UpdateDocument();
        InvalidatePreview();
        Status.Text = "已修改";
    }

    private void Restore(List<Snapshot> source, List<Snapshot> destination)
    {
        if (source.Count == 0) return;
        var state = source[^1];
        var next = Storage.Parse(state.Data);
        Push(destination, new Snapshot(content, selectedTrack, Roll.GroupIndex));
        source.RemoveAt(source.Count - 1);
        content = state.Data;
        project = next;
        selectedTrack = state.Track;
        BindTrack(state.Group);
        UpdateDocument();
        InvalidatePreview();
        Status.Text = source == undo ? "已撤销" : "已重做";
    }

    private bool CanReplace()
    {
        if (saved == content) return true;
        return MessageBox.Show(this, "保存当前工程的更改吗？", "RynthV",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => Save(false),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    private bool Save(bool saveAs)
    {
        string? target = path;
        if (saveAs || target == null)
        {
            var dialog = new SaveFileDialog
            {
                Title = "保存工程", Filter = "Synthesizer V 工程|*.svp", DefaultExt = ".svp",
                FileName = Path.GetFileName(path) ?? "新工程.svp"
            };
            if (dialog.ShowDialog(this) != true) return false;
            target = dialog.FileName;
        }
        try
        {
            Storage.Save(target, project);
            path = target;
            saved = content = Storage.Serialize(project);
            UpdateDocument();
            Status.Text = $"已保存 {target}";
            return true;
        }
        catch (Exception ex) { Error(ex); return false; }
    }

    private void PickProject(bool midi)
    {
        var dialog = new OpenFileDialog
        {
            Title = midi ? "导入 MIDI 为新工程" : "打开工程",
            Filter = midi ? "MIDI 序列|*.mid;*.midi" : "Synthesizer V 工程|*.svp"
        };
        if (dialog.ShowDialog(this) == true) LoadFile(dialog.FileName);
    }

    private void LoadFile(string file)
    {
        switch (Path.GetExtension(file).ToLowerInvariant())
        {
            case ".svp":
                if (CanReplace()) SetDocument(Storage.Load(file), file);
                break;
            case ".mid": case ".midi":
                if (!CanReplace()) return;
                var imported = Midi.Load(file, out var warnings);
                SetDocument(imported, null, imported: true);
                Status.Text = $"已导入 {Path.GetFileName(file)}，请保存为 SVP 工程";
                if (warnings.Count > 0)
                    MessageBox.Show(this, string.Join("\n", warnings.Take(12)), "MIDI 导入提示");
                break;
            case ".wav": AddBacking(file); break;
            default: throw new InvalidDataException("请打开 SVP、MIDI 或 WAV 文件。");
        }
    }

    private void AddTrack(Track track)
    {
        int previous = selectedTrack;
        selectedTrack = project.Tracks.Count;
        project.Tracks.Add(track);
        RecordEdit(previous);
    }

    private void RemoveTrack()
    {
        if (project.Tracks.Count < 2) return;
        int previous = selectedTrack;
        var group = Current.MainGroup;
        project.Tracks.RemoveAt(selectedTrack);
        // Other tracks can still reference the old main group.
        if (project.Tracks.Any(t => t.Groups.Any(r => r.GroupId == group.Uuid)))
            project.Library.Add(group);
        selectedTrack = Math.Min(selectedTrack, project.Tracks.Count - 1);
        RecordEdit(previous);
    }

    private void PickBacking()
    {
        var dialog = new OpenFileDialog { Title = "添加 WAV 伴奏", Filter = "WAV 音频|*.wav" };
        if (dialog.ShowDialog(this) == true) AddBacking(dialog.FileName);
    }

    private void AddBacking(string file)
    {
        var clip = new AudioClip { Path = file, DurationSeconds = Synth.WaveDuration(file) };
        var track = new Track { Name = Path.GetFileNameWithoutExtension(file), Instrumental = new() { Clip = clip } };
        track.MainRef.IsInstrumental = true;
        AddTrack(track);
    }
}
