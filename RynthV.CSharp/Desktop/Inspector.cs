using Microsoft.Win32;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RynthV.Desktop;

public partial class MainWindow
{
    private bool populating;

    private void PopulateTracks()
    {
        populating = true;
        try
        {
            TrackList.ItemsSource = project.Tracks.Select((t, i) => new
            {
                Index = $"{i + 1:00}",
                Name = t.Name,
                Detail = (t.Instrumental?.Clip is { } clip ? $"伴奏 · {clip.DurationSeconds:0.0} 秒" :
                    $"{t.MainGroup.Notes.Count} 个音符" + (t.Groups.Count > 0 ? $" · {t.Groups.Count} 组" : ""))
                    + (t.Mixer.Mute ? "   M" : "") + (t.Mixer.Solo ? "   S" : "")
            }).ToList();
            TrackList.SelectedIndex = selectedTrack;
            TrackList.ScrollIntoView(TrackList.SelectedItem);
            TrackTitle.Text = $"音轨  {project.Tracks.Count}";
            RemoveTrackButton.IsEnabled = project.Tracks.Count > 1;
        }
        finally { populating = false; }
    }

    private void BindTrack(int? groupIndex = null)
    {
        PopulateTracks();
        SelectTrackGroup(groupIndex);
    }

    private void TrackSelected(object sender, SelectionChangedEventArgs e)
    {
        if (populating || !ready || TrackList.SelectedIndex < 0) return;
        selectedTrack = TrackList.SelectedIndex;
        SelectTrackGroup();
    }

    private void SelectTrackGroup(int? groupIndex = null)
    {
        var groups = project.Library.Concat(project.Tracks.Select(t => t.MainGroup)).ToDictionary(g => g.Uuid);
        int index = groupIndex ?? (Current.MainGroup.Notes.Count == 0 && Current.Groups.Count > 0 ? 1 : 0);
        populating = true;
        try
        {
            GroupSelector.ItemsSource = Current.Groups.Select((r, i) =>
                $"{i + 1:00}  ·  {groups[r.GroupId].Name}").Prepend("主音符组").ToArray();
            GroupSelector.SelectedIndex = index;
        }
        finally { populating = false; }
        BindGroup(index);
    }

    private void GroupSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || populating || GroupSelector.SelectedIndex < 0) return;
        BindGroup(GroupSelector.SelectedIndex);
    }

    private void BindGroup(int index)
    {
        Roll.Bind(project, Current, index);
        var reference = Roll.Reference;
        int count = project.Tracks.SelectMany(t => t.References()).Count(r => r.GroupId == reference.GroupId);
        GroupPanel.Visibility = Current.Groups.Count > 0 || count > 1 ? Visibility.Visible : Visibility.Collapsed;
        double beats = reference.BlickOffset / (double)TimeAxis.Quarter;
        GroupInfo.Text = $"偏移 {beats:0.##} 拍  ·  移调 {reference.PitchOffset}" +
            (reference.Mute ? "  ·  已静音" : "") +
            (count > 1 ? $"\n共享组，编辑会同步到 {count} 处" : "");
        ShowFields();
        UpdateHint();
    }

    private static void Display(TextBox box, string text) => box.Tag = box.Text = text;

    private void ShowFields()
    {
        Display(BpmField, project.Time.Tempo[0].Bpm.ToString("0.###"));
        var meter = project.Time.Meter[0];
        MeterLabel.Text = $"{meter.Numerator}/{meter.Denominator}";
        Display(TrackNameField, Current.Name);
        ShowTrackVoice();
        var mixer = Current.Mixer;
        Display(GainField, mixer.GainDecibel.ToString("0.##"));
        Display(PanField, (mixer.Pan * 100).ToString("0.##"));
        MuteButton.IsChecked = mixer.Mute;
        SoloButton.IsChecked = mixer.Solo;
        BackingPanel.Visibility = Current.Instrumental?.Clip != null ? Visibility.Visible : Visibility.Collapsed;
        if (Current.Instrumental?.Clip is { } clip) Display(OffsetField, clip.OnsetSeconds.ToString("0.###"));
        ShowNote();
        ShowPosition();
        ShowLane();
    }

    private void ShowNote()
    {
        RefreshRetakes();
        var note = Roll.SelectedNote;
        NotePanel.IsEnabled = note != null;
        Display(LyricsField, note?.Lyrics ?? "");
        Display(PhonemesField, note?.Phonemes ?? "");
        Display(PitchField, note == null ? "" : (note.Pitch + Roll.Reference.PitchOffset).ToString());
        if (note == null)
        {
            NoteLabel.Text = Current.IsInstrumental ? "伴奏轨不包含可编辑音符" : "选择一个音符以编辑歌词和音高";
            return;
        }
        int selected = Roll.SelectedNotes.Count;
        long start = note.Onset + Roll.Reference.BlickOffset;
        double beats = note.Duration / (double)TimeAxis.Quarter;
        NoteLabel.Text = $"{project.Time.Seconds(start):0.000} 秒   ·   {beats:0.###} 拍" +
            (selected > 1 ? $"   ·   已选 {selected} 个" : "");
    }

    private void UpdateHint() => Hint.Text = Current.Instrumental?.Clip is { } clip
        ? $"伴奏   {clip.Path}" : (Roll.DrawMode ? "单击写入，拖动调整时值" : "拖动框选，Ctrl + 单击写入")
            + "    ·    双击填词    ·    Ctrl + 滚轮缩放    ·    F1 帮助";

    private void MixToggled(object sender, RoutedEventArgs e)
    {
        Current.Mixer.Mute = MuteButton.IsChecked == true;
        Current.Mixer.Solo = SoloButton.IsChecked == true;
        RecordEdit();
    }

    private void CommitField(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!ready || sender is not TextBox box || box.Text == (string?)box.Tag) return;
        string text = box.Text.Trim();
        double Number(double min, double max)
        {
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ||
                !double.IsFinite(value) || value < min || value > max)
                throw new FormatException($"请输入 {min} 至 {max} 之间的数值。");
            return value;
        }

        try
        {
            if (box == TrackNameField)
            {
                if (text.Length == 0) throw new FormatException("音轨名称不能为空。");
                Current.Name = text;
            }
            else if (box == BpmField) project.Time.Tempo[0].Bpm = Number(1, 999);
            else if (box == GainField) Current.Mixer.GainDecibel = Number(-120, 36);
            else if (box == PanField) Current.Mixer.Pan = Number(-100, 100) / 100;
            else if (box == OffsetField && Current.Instrumental?.Clip is { } clip)
                clip.OnsetSeconds = Number(0, 600);
            else if (Roll.SelectedNote is { } note)
            {
                if (box == LyricsField) ChangeLyric(note, text);
                else if (box == PhonemesField) note.Phonemes = text;
                else if (box == PitchField)
                {
                    if (!int.TryParse(text, out int pitch) || pitch is < 0 or > 127 ||
                        pitch - Roll.Reference.PitchOffset is < 0 or > 127)
                        throw new FormatException("请输入 0 至 127 之间且符合音轨移调范围的 MIDI 音高。");
                    note.Pitch = pitch - Roll.Reference.PitchOffset;
                }
                else return;
            }
            RecordEdit();
            ShowFields();
        }
        catch (FormatException ex)
        {
            box.Text = (string?)box.Tag ?? "";
            Status.Text = ex.Message;
        }
    }

    private void GridChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || GridSelector.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        int divisions = int.Parse(tag, CultureInfo.InvariantCulture);
        Roll.Grid = divisions == 0 ? 0 : TimeAxis.Quarter / divisions;
        SnapButton.IsEnabled = divisions > 0;
    }

    private void RenderSettingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready) UpdateSettings(true);
    }

    internal static string? PickResource(Window owner, string action)
    {
        bool voice = action is "Voice" or "VoiceFolder";
        if (action == "DictClear") return "";
        if (action is "VoiceFolder" or "DictFolder")
        {
            var folder = new OpenFolderDialog { Title = voice ? "选择解码模型目录" : "选择词典目录" };
            return folder.ShowDialog(owner) == true ? folder.FolderName : null;
        }
        var file = new OpenFileDialog { Filter = voice ? "声库|*.svpk;*.nofs" : "发音词典|*.json" };
        return file.ShowDialog(owner) == true ? file.FileName : null;
    }

    private void ChooseResource(string action)
    {
        if (PickResource(this, action) is not { } resource) return;
        if (action is "Voice" or "VoiceFolder") settings.Voice = resource;
        else settings.Dictionary = resource;
        UpdateSettings(true);
    }

    private void UpdateSettings(bool save)
    {
        settings.Language = (string)LanguageSelector.SelectedValue;
        settings.PitchMode = (string)PitchSelector.SelectedValue;
        VoiceLabel.Text = settings.Voice.Length == 0 ? "选择声库…" : Path.GetFileName(settings.Voice);
        VoiceLabel.ToolTip = settings.Voice;
        DictLabel.Text = settings.Dictionary.Length == 0 ? "选择词典…" : Path.GetFileName(settings.Dictionary);
        DictLabel.ToolTip = settings.Dictionary;
        ShowTrackVoice();
        if (save)
        {
            RefreshRetakes();
            InvalidatePreview();
            Run(settings.Save);
        }
    }

    private string TrackLanguage => Current.SingingVoice?.Language ?? settings.Language;
    private string VoicePath => Current.SingingVoice?.Voice ?? settings.Voice;

    private void ShowTrackVoice()
    {
        TrackVoiceButton.Visibility = Current.IsInstrumental ? Visibility.Collapsed : Visibility.Visible;
        var label = Current.SingingVoice == null ? "跟随全局" : "本轨声库";
        TrackVoiceLabel.Text = $"{label} · {(VoicePath.Length == 0 ? "未设置" : Path.GetFileName(VoicePath))}";
        TrackVoiceButton.ToolTip = $"设置本轨声库、词典和语言\n{VoicePath}".TrimEnd();
        Roll.DefaultLyrics = TrackLanguage switch
        {
            "mandarin" or "cantonese" => "啦",
            "japanese" => "ら",
            _ => "la"
        };
    }

    private void ChooseTrackVoice(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (Current.IsInstrumental) return;
        var dialog = new TrackVoiceDialog(Current, settings, LanguageSelector) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        Current.SingingVoice = dialog.Result;
        RecordEdit();
    });

    private static void ChangeLyric(Note note, string lyric)
    {
        if (note.Lyrics == lyric) return;
        note.Lyrics = lyric;
        note.Phonemes = "";
        note.Attributes.Remove("phonemes");
    }

    private void FillLyrics()
    {
        if (Current.IsInstrumental) return;
        var notes = Roll.SelectedNotes;
        if (notes.Count == 0) notes = Roll.VisibleNotes.OrderBy(n => n.Onset).ToArray();
        if (notes.Count == 0) { Status.Text = "请先写入音符"; return; }
        var dialog = new LyricsDialog(notes, TrackLanguage) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        for (int i = 0; i < dialog.Words.Length; i++)
            ChangeLyric(notes[i], dialog.Words[i]);
        RecordEdit();
    }
}
