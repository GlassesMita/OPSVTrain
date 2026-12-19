using System.Windows;
using System.Windows.Threading;

namespace RynthV.Desktop;

public partial class MainWindow
{
    private readonly LiveSession session = new();
    private PreviewPlayer preview = null!;
    private readonly DispatcherTimer timer = new();
    private readonly DispatcherTimer debounce = new();
    private int revision;
    private bool pending, playing;
    private string? updateError;
    private double? pausedSeconds;
    private (long Start, long End)? selectedLoop;
    private DateTime checkDeviceUntil;
    private const string LoopTip = "循环播放  L    ·    按选中音符循环  Shift+L";

    private void SetupPlayback()
    {
        preview = new PreviewPlayer(session);
        timer.Tick += Advance;
        debounce.Tick += (_, _) => RefreshSession();
    }

    private RenderOptions Options() => new(settings.Voice,
        string.IsNullOrWhiteSpace(settings.Dictionary) ? null : settings.Dictionary,
        settings.Language, settings.PitchMode);

    private void WatchPlayback()
    {
        timer.Interval = TimeSpan.FromMilliseconds(playing ? 30 : 120);
        timer.Start();
    }

    private void ResetTransport()
    {
        playing = false;
        pausedSeconds = null;
        selectedLoop = null;
        LoopButton.IsChecked = false;
        LoopButton.ToolTip = LoopTip;
        PlayButton.Content = "\uE768";
        preview.Set(0, false);
    }

    // Editing withdraws queued PCM immediately. Keep the user's play intent
    // while short bursts of drag, keyboard and inspector edits settle.
    private void InvalidatePreview()
    {
        revision++;
        pending = true;
        updateError = null;
        pausedSeconds = null;
        preview.Set(StartSeconds(), false);
        debounce.Stop();
        debounce.Interval = TimeSpan.FromMilliseconds(playing ? 55 : 180);
        debounce.Start();
        WatchPlayback();
    }

    private async void RefreshSession()
    {
        debounce.Stop();
        int generation = revision;
        string snapshot = content;
        try
        {
            // The mutable editor and the cache worker must never share notes.
            var isolated = await Task.Run(() => Storage.Parse(snapshot));
            if (generation != revision || closed) return;
            session.Update(isolated, Options(), StartSeconds());
            pending = false;
            if (playing) Play();
        }
        catch (Exception ex)
        {
            if (generation != revision || closed) return;
            pending = false;
            updateError = ex.Message;
            Pause();
        }
        WatchPlayback();
    }

    private void ShowPosition()
    {
        double seconds = playing && !pending ? preview.State.Position : StartSeconds();
        PositionLabel.Text = $"{Math.Floor(seconds / 60):00}:{seconds % 60:00.000}";
    }

    private double StartSeconds() => pausedSeconds ??
        (Roll.Playhead == 0 ? 0 : Math.Max(0, project.Time.Seconds(Roll.Playhead)));

    private void Advance(object? sender, EventArgs e)
    {
        var audio = preview.State;
        string? error = updateError ?? audio.Error ?? (pending ? null : session.Error);
        double progress = pending ? 0 : Math.Clamp(session.Progress, 0, 1);
        if (error != null)
        {
            if (playing)
            {
                updateError ??= audio.Error;
                Pause();
            }
            LiveLabel.Text = "试听异常  ·  " + error;
        }
        else if (pending) LiveLabel.Text = "正在更新试听…";
        else if (playing)
        {
            Roll.Playhead = project.Time.Blick(audio.Position);
            ShowPosition();
            if (!audio.Playing)
            {
                Pause();
                LiveLabel.Text = "播放完毕";
            }
            else
                LiveLabel.Text = (audio.Buffering ? "缓冲中" : "实时播放") + $"  ·  已合成 {progress:P0}";
        }
        else LiveLabel.Text = progress < 1 ? $"后台合成 {progress:P0}"
            : session.DurationSeconds <= 0 ? "等待音符"
            : session.PhraseCount > 0 ? $"试听就绪  ·  复用 {session.ReusedPhrases}/{session.PhraseCount} 段"
            : "试听就绪";

        if (work == null)
        {
            BusyBar.Visibility = error == null && (pending || progress < 1)
                ? Visibility.Visible : Visibility.Collapsed;
            BusyBar.IsIndeterminate = pending;
            BusyBar.Value = 100 * progress;
        }
        if (!playing && !pending && (error != null || progress >= 1)
            && DateTime.UtcNow > checkDeviceUntil)
            timer.Stop();
    }

    private void Pause()
    {
        if (playing && !pending)
        {
            pausedSeconds = preview.State.Position;
            Roll.Playhead = project.Time.Blick(pausedSeconds.Value);
        }
        playing = false;
        preview.Set(StartSeconds(), false);
        PlayButton.Content = "\uE768";
        ShowPosition();
        WatchPlayback();
    }

    private void Stop()
    {
        playing = false;
        pausedSeconds = null;
        preview.Set(0, false);
        PlayButton.Content = "\uE768";
        work?.Cancel();
        Roll.Playhead = 0;
        ShowPosition();
        Status.Text = work == null ? "已停止" : "正在取消导出…";
        WatchPlayback();
    }

    private void Seek(long position)
    {
        pausedSeconds = null;
        Roll.Playhead = position;
        if (!pending && updateError == null)
        {
            if (playing) Play();
            else Prioritize(StartSeconds());
        }
        ShowPosition();
        WatchPlayback();
    }

    private void Audition(int midi)
    {
        preview.Audition(midi);
        checkDeviceUntil = DateTime.UtcNow.AddSeconds(4);
        WatchPlayback();
    }

    private bool Prioritize(double seconds)
    {
        try { session.Seek(seconds); return true; }
        catch (Exception error)
        {
            updateError = error.Message;
            Pause();
            return false;
        }
    }

    private void Play()
    {
        double start = StartSeconds();
        PreviewPlayer.Loop? range = null;
        if (LoopButton.IsChecked == true)
        {
            range = selectedLoop is { } part
                ? new PreviewPlayer.Loop(PreviewPlayer.Frame(project.Time.Seconds(part.Start)),
                    PreviewPlayer.Frame(project.Time.Seconds(part.End)))
                : new PreviewPlayer.Loop(0, long.MaxValue);
            if (range.Value.End <= range.Value.Start)
            {
                LoopButton.IsChecked = false;
                range = null;
            }
        }
        if (session.DurationSeconds > 0 && start >= session.DurationSeconds) start = 0;
        if (range is { } repeat && (PreviewPlayer.Frame(start) < repeat.Start || PreviewPlayer.Frame(start) >= repeat.End))
            start = repeat.Start / (double)LiveSession.SampleRate;
        pausedSeconds = null;
        if (!Prioritize(start)) return;
        preview.Set(start, true, range);
        PlayButton.Content = "\uE769";
        WatchPlayback();
    }

    private void TogglePlay()
    {
        if (work != null) return;
        if (playing) { Pause(); Status.Text = "已暂停"; return; }
        if (!pending && (updateError != null || session.Error != null)) InvalidatePreview();
        playing = true;
        PlayButton.Content = "\uE769";
        if (pending)
        {
            if (debounce.IsEnabled) RefreshSession();
            WatchPlayback();
        }
        else Play();
    }

    private void SetLoop(bool fromNotes)
    {
        if (fromNotes)
        {
            var ranges = Roll.SelectedNotes.Select(Roll.Reference.NoteRange).OfType<(long Start, long End)>().ToList();
            if (ranges.Count == 0) { Status.Text = "请先选择要循环的音符"; return; }
            var part = (Start: ranges.Min(r => r.Start), End: ranges.Max(r => r.End));
            selectedLoop = part;
            LoopButton.IsChecked = true;
            LoopButton.ToolTip = $"循环 {project.Time.Seconds(part.Start):0.00} – {project.Time.Seconds(part.End):0.00} 秒";
            Status.Text = (string)LoopButton.ToolTip;
            Seek(part.Start);
            return;
        }
        selectedLoop = null;
        LoopButton.ToolTip = LoopTip;
        Status.Text = LoopButton.IsChecked == true ? "循环全曲" : "已关闭循环";
        if (playing && !pending) Play();
    }
}
