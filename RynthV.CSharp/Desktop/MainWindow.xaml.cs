using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RynthV.Desktop;

public partial class MainWindow : Window
{
    private Project project = new();
    private Settings settings = new();
    private int selectedTrack;
    private Track Current => project.Tracks[selectedTrack];
    private bool ready;
    private bool closed;

    public MainWindow(string? initialPath)
    {
        InitializeComponent();
        try { settings = Settings.Load(); }
        catch (Exception ex) { Error(ex); }
        LanguageSelector.SelectedValue = settings.Language;
        PitchSelector.SelectedValue = settings.PitchMode;
        if (LanguageSelector.SelectedIndex < 0) LanguageSelector.SelectedIndex = 0;
        if (PitchSelector.SelectedIndex < 0) PitchSelector.SelectedIndex = 0;

        Roll.Edited += () => RecordEdit();
        Roll.SelectionChanged += ShowNote;
        Roll.EditNoteRequested += () => { LyricsField.Focus(); LyricsField.SelectAll(); };
        Roll.ZoomChanged += () => ZoomLabel.Content = $"{Roll.ZoomLevel * 100:0}%";
        Roll.KeyPressed += Audition;
        Roll.SeekRequested += Seek;
        LaneHost.Child = Roll.Lane;
        Roll.Lane.Readout += text => LaneValue.Text = text;
        Roll.Lane.Edited += () => RecordEdit();
        SetupPlayback();
        ready = true;
        UpdateSettings(false);
        SetDocument(project, null);
        Loaded += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(initialPath)) Run(() => LoadFile(Path.GetFullPath(initialPath)));
            Roll.Focus();
        };
    }

    private void Error(Exception ex)
    {
        Status.Text = ex.Message;
        MessageBox.Show(this, ex.Message, "RynthV", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { Error(ex); }
    }

    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (e.Source is FrameworkElement { Tag: string action }) Execute(action);
    }

    private void Execute(string action)
    {
        if (Keyboard.FocusedElement is TextBox) Roll.Focus();
        Run(() =>
        {
            switch (action)
            {
                case "New": if (CanReplace()) SetDocument(new Project(), null); break;
                case "Open": PickProject(false); break;
                case "Midi": PickProject(true); break;
                case "Backing": PickBacking(); break;
                case "Save": case "SaveAs": Save(action == "SaveAs"); break;
                case "Close": Close(); break;
                case "TrackAdd": AddTrack(new Track { Name = $"歌声 {project.Tracks.Count + 1}" }); break;
                case "TrackRemove": RemoveTrack(); break;
                case "Undo": Restore(undo, redo); break;
                case "Redo": Restore(redo, undo); break;
                case "Copy": Roll.Copy(); break;
                case "Cut": Roll.Cut(); break;
                case "Paste": Roll.Paste(); break;
                case "Delete": Roll.DeleteSelection(); break;
                case "All": Roll.SelectAll(); break;
                case "Snap": Roll.Quantize(); break;
                case "Fill": FillLyrics(); break;
                case "Retake": case "PruneRetakes": RunRetake(action); break;
                case "Draw": case "Select":
                    Roll.DrawMode = action == "Draw";
                    DrawButton.IsChecked = Roll.DrawMode;
                    SelectButton.IsChecked = !Roll.DrawMode;
                    UpdateHint();
                    break;
                case "ZoomIn": Roll.Zoom(1.25); break;
                case "ZoomOut": Roll.Zoom(0.8); break;
                case "ZoomReset": Roll.Zoom(1 / Roll.ZoomLevel); break;
                case "Voice": case "Dictionary": case "DictClear": case "VoiceFolder": case "DictFolder":
                    ChooseResource(action);
                    break;
                case "Play": TogglePlay(); break;
                case "LoopToggle": LoopButton.IsChecked = LoopButton.IsChecked != true; SetLoop(false); break;
                case "Loop": SetLoop(false); break;
                case "LoopNotes": SetLoop(true); break;
                case "ClickToggle": ClickButton.IsChecked = ClickButton.IsChecked != true; goto case "Click";
                case "Click":
                    session.Metronome = ClickButton.IsChecked == true;
                    Status.Text = session.Metronome ? "试听节拍器已开启" : "试听节拍器已关闭";
                    WatchPlayback();
                    break;
                case "Stop": Stop(); break;
                case "Rewind": Seek(0); break;
                case "Export": Export(); break;
                case "Help":
                    MessageBox.Show(this, "画笔模式下，单击空白处写入音符，拖动可设定时值。\n" +
                        "拖动边缘调整时值，按住 Alt 拖动可复制，Shift 拖动可框选。\n" +
                        "双击音符输入歌词，Ctrl+L 批量填词。音符在同一歌声轨内不应重叠。\n\n" +
                        "滚轮上下滚动，Shift+滚轮左右移动，Ctrl+滚轮缩放。\n" +
                        "单击标尺定位，空格播放或暂停，Esc 停止。合成中的片段就绪后会自动续播。\n" +
                        "L 循环全曲，Shift+L 循环选中音符，M 开关节拍器。循环与节拍器仅用于试听。\n" +
                        "可在音轨列表上方切换音符组。修改共享组会同步影响全部引用。\n" +
                        "参数曲线作用于当前音符组。左键拖动绘制，右键擦除，Esc 取消本次绘制。\n" +
                        "SVP、MIDI 与 WAV 可以拖入窗口，伴奏文件按路径引用。", "编辑操作");
                    break;
            }
            if (IsActive && !closed) Roll.Focus();
        });
    }

    private void OnShortcut(object sender, KeyEventArgs e)
    {
        if (Roll.Lane.IsMouseCaptured)
        {
            if (e.Key == Key.Escape) Roll.Lane.Cancel();
            e.Handled = true;
            return;
        }
        var mods = Keyboard.Modifiers;
        bool typing = Keyboard.FocusedElement is TextBox;
        if (typing && e.Key is Key.Enter or Key.Escape)
        {
            if (e.Key == Key.Escape && Keyboard.FocusedElement is TextBox box)
                box.Text = (string?)box.Tag ?? "";
            Roll.Focus();
            e.Handled = true;
            return;
        }
        string? action = (mods, e.Key == Key.System ? e.SystemKey : e.Key) switch
        {
            (ModifierKeys.Control, Key.N) => "New",
            (ModifierKeys.Control, Key.O) => "Open",
            (ModifierKeys.Control, Key.I) => "Midi",
            (ModifierKeys.Control, Key.S) => "Save",
            (ModifierKeys.Control | ModifierKeys.Shift, Key.S) => "SaveAs",
            (ModifierKeys.Control, Key.E) => "Export",
            (ModifierKeys.Control, Key.T) => "TrackAdd",
            (ModifierKeys.Control, Key.L) => "Fill",
            (ModifierKeys.Alt, Key.T) => "Retake",
            (ModifierKeys.Alt | ModifierKeys.Shift, Key.T) => "PruneRetakes",
            (ModifierKeys.None, Key.F1) => "Help",
            _ when typing || Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true } or ComboBoxItem => null,
            (ModifierKeys.Control, Key.Z) => "Undo",
            (ModifierKeys.Control, Key.Y) or (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => "Redo",
            (ModifierKeys.None, Key.Q) => "Snap",
            (ModifierKeys.None, Key.L) => "LoopToggle",
            (ModifierKeys.Shift, Key.L) => "LoopNotes",
            (ModifierKeys.None, Key.M) => "ClickToggle",
            (ModifierKeys.None, Key.Space) => "Play",
            (ModifierKeys.None, Key.Home) => "Rewind",
            (ModifierKeys.None, Key.Escape) when !Roll.IsMouseCaptured => "Stop",
            _ => null
        };
        if (action == null) return;
        e.Handled = true;
        if (!e.IsRepeat) Execute(action);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
            Run(() => { Roll.Focus(); LoadFile(paths[0]); });
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        Roll.Focus();
        if (work != null && MessageBox.Show(this, "导出仍在进行，取消任务并退出？", "RynthV",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }
        if (work != null)
        {
            closeAfterRender = true;
            e.Cancel = true;
            IsEnabled = false;
            Stop();
            return;
        }
        closeAfterRender = false;
        IsEnabled = true;
        if (!CanReplace()) { e.Cancel = true; return; }
        closed = true;
        Stop();
        timer.Stop();
        debounce.Stop();
        preview.Dispose();
        session.Dispose();
    }
}
