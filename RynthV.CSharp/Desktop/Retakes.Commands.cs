using System.IO;
using System.Windows;

namespace RynthV.Desktop;

public partial class MainWindow
{
    private bool retakesConnected;

    private TakeEditing? CurrentTakes()
    {
        if (Current.IsInstrumental) return null;
        if (RetakesPanel.ForGroup)
            return Roll.VisibleNotes.Any() ? new TakeEditing([Roll.Reference.Takes]) : null;
        var sets = Roll.SelectedNotes.Where(n => Roll.Reference.NoteRange(n) != null).Select(n => n.Takes).ToArray();
        return sets.Length == 0 ? null : new TakeEditing(sets);
    }

    private string? RetakeUnavailable(TakeEditing? editor)
    {
        if (Current.IsInstrumental) return "伴奏轨没有重录采样。";
        if (editor == null) return RetakesPanel.ForGroup ? "当前组实例没有可见音符。" : "请在卷帘中选择要重录的音符。";
        if (!File.Exists(VoicePath) && !Directory.Exists(VoicePath)) return "请先为当前音轨或全局选择可用声库。";
        return null;
    }

    private void RefreshRetakes()
    {
        if (Roll.Reference == null) return;
        if (!retakesConnected)
        {
            RetakesPanel.ScopeChanged += RefreshRetakes;
            RetakesPanel.Requested += (action, value) => Run(() => EditRetakes(action, value));
            RetakesPanel.MarkersChanged += show => { Roll.ShowRetakes = show; Roll.InvalidateVisual(); };
            Roll.RetakeRequested += RetakesPanel.OpenNoteChoices;
            retakesConnected = true;
        }
        var editor = CurrentTakes();
        RetakesPanel.Refresh(editor?.State, Current.IsInstrumental, RetakeUnavailable(editor));
    }

    private void RunRetake(string action) => EditRetakes(
        action == "PruneRetakes" ? TakeAction.Prune : TakeAction.Create, (int)RetakeComponent.All);

    private void EditRetakes(TakeAction action, int value)
    {
        if (Roll.IsMouseCaptured || Roll.Lane.IsMouseCaptured)
        {
            Status.Text = "请先结束当前编辑。";
            return;
        }
        var editor = CurrentTakes();
        if (editor == null || action == TakeAction.Create && RetakeUnavailable(editor) != null)
        {
            Status.Text = RetakeUnavailable(editor);
            RefreshRetakes();
            return;
        }

        // Every multi-note operation goes through a single undo snapshot and
        // the normal preview invalidation path. No synthesis runs on the UI thread.
        switch (action)
        {
            case TakeAction.Create:
                editor.Create((RetakeComponent)value);
                break;
            case TakeAction.Select:
                if (!editor.Select(value)) return;
                break;
            case TakeAction.Previous:
            case TakeAction.Next:
                if (!editor.Step(action == TakeAction.Previous ? -1 : 1)) return;
                break;
            case TakeAction.Favorite:
                if (!editor.SetLiked(editor.State.Liked != true)) return;
                break;
            case TakeAction.Prune:
                var state = editor.State;
                if (!state.CanPrune)
                {
                    Status.Text = "没有未使用的重录采样。";
                    return;
                }
                if (state.PrunableLikes > 0 && MessageBox.Show(this,
                        $"裁剪会删除 {state.PrunableLikes} 个已收藏的采样，仅保留默认和当前使用的采样。继续吗？",
                        "裁剪重录采样", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                    != MessageBoxResult.Yes) return;
                if (!editor.Prune()) return;
                break;
        }
        RecordEdit();
    }
}
