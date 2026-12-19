using Microsoft.Win32;
using System.IO;
using System.Windows;

namespace RynthV.Desktop;

public partial class MainWindow
{
    private CancellationTokenSource? work;
    private bool closeAfterRender;

    private void Export()
    {
        if (work != null) return;
        var dialog = new SaveFileDialog
        {
            Title = "导出 WAV 混音", Filter = "浮点 WAV 音频|*.wav", DefaultExt = ".wav",
            FileName = (Path.GetFileNameWithoutExtension(path) ?? "混音") + ".wav",
            OverwritePrompt = false
        };
        while (dialog.ShowDialog(this) == true)
        {
            if (!Path.Exists(dialog.FileName)) { Render(dialog.FileName); break; }
            MessageBox.Show(this, "目标已存在，请选择新的文件名。", "导出混音");
        }
    }

    // Offline export uses a complete float mix, independent of preview,
    // transport position, looping and the metronome.
    private async void Render(string destination)
    {
        Pause();
        using var source = new CancellationTokenSource();
        work = source;
        var token = source.Token;
        PlayButton.IsEnabled = ExportButton.IsEnabled = false;
        BusyBar.Visibility = Visibility.Visible;
        BusyBar.IsIndeterminate = true;
        Status.Text = "正在导出混音    ·    Esc 取消";
        try
        {
            string snapshot = content;
            var options = Options();
            var report = await Task.Run(() =>
            {
                string file = Path.Combine(Path.GetDirectoryName(destination)!, $"RynthV-{Guid.NewGuid():N}.wav");
                try
                {
                    var result = Synth.Render(Storage.Parse(snapshot), options, file, cancellationToken: token);
                    token.ThrowIfCancellationRequested();
                    File.Move(file, destination);
                    return result;
                }
                finally { File.Delete(file); }
            }, token);
            Status.Text = $"已导出 {report.DurationSeconds:0.00} 秒  ·  {report.Channels} 声道  ·  {destination}";
        }
        catch (OperationCanceledException) { Status.Text = "导出已取消"; }
        catch (Exception ex) { Error(ex); }
        finally
        {
            work = null;
            BusyBar.IsIndeterminate = false;
            BusyBar.Visibility = Visibility.Collapsed;
            PlayButton.IsEnabled = ExportButton.IsEnabled = true;
            if (closeAfterRender) Close();
        }
    }
}
