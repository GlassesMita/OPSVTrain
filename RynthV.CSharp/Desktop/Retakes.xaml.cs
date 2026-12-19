using System.Windows;
using System.Windows.Controls;

namespace RynthV.Desktop;

internal enum TakeAction { Create, Select, Previous, Next, Favorite, Prune }

public partial class Retakes : UserControl
{
    private sealed record Choice(int? Id, string Label)
    {
        public override string ToString() => Label;
    }

    private bool updating;
    internal event Action? ScopeChanged;
    internal event Action<bool>? MarkersChanged;
    internal event Action<TakeAction, int>? Requested;
    internal bool ForGroup => GroupScope.IsChecked == true;

    public Retakes() => InitializeComponent();

    internal void Refresh(TakeSelection? state, bool instrumental, string? unavailable)
    {
        Visibility = instrumental ? Visibility.Collapsed : Visibility.Visible;
        updating = true;
        try
        {
            var choices = new List<Choice>();
            if (state?.ActiveId == null)
                choices.Add(new(null, state == null ? "默认采样" : "多个采样"));
            if (state != null)
                foreach (int id in state.CommonIds)
                {
                    string label = id == 0 ? "默认采样" : $"重录 {id}";
                    choices.Add(new(id, state.LikedIds.Contains(id) ? $"★ {label}" : label));
                }
            Choices.ItemsSource = choices;
            Choices.SelectedIndex = choices.FindIndex(c => c.Id == state?.ActiveId);
            Choices.IsEnabled = state != null && choices.Count > 1;
            Previous.IsEnabled = state?.PreviousId != null;
            Next.IsEnabled = state?.NextId != null;
            Prune.IsEnabled = state?.CanPrune == true;
            Favorite.IsEnabled = state != null;
            Favorite.IsChecked = state?.Liked == true;
            Favorite.Content = state?.Liked == true ? "★" : state is { Liked: null } ? "◐" : "☆";
            Favorite.ToolTip = state?.Liked == true ? "取消收藏当前采样" : "收藏各自当前使用的采样";
            CreateButtons.IsEnabled = PitchTimbre.IsEnabled = unavailable == null;
            Hint.Text = unavailable ?? (ForGroup ? "当前实例" : $"已选 {state!.Count} 个音符")
                + "  ·  时值使用本地音素时长调整。";
        }
        finally { updating = false; }
    }

    private void ScopeClick(object sender, RoutedEventArgs e)
    {
        GroupScope.IsChecked = sender == GroupScope;
        NotesScope.IsChecked = !ForGroup;
        ScopeChanged?.Invoke();
    }

    internal void OpenNoteChoices()
    {
        GroupScope.IsChecked = false;
        NotesScope.IsChecked = true;
        ScopeChanged?.Invoke();
        BringIntoView();
        Choices.Focus();
        Choices.IsDropDownOpen = true;
    }

    private void MarkersClick(object sender, RoutedEventArgs e) => MarkersChanged?.Invoke(Markers.IsChecked == true);

    private void Choose(object sender, SelectionChangedEventArgs e)
    {
        if (updating) return;
        if (Choices.SelectedItem is Choice { Id: int id }) Requested?.Invoke(TakeAction.Select, id);
    }

    private void ActionClick(object sender, RoutedEventArgs e)
    {
        if (sender == Previous) Requested?.Invoke(TakeAction.Previous, 0);
        else if (sender == Next) Requested?.Invoke(TakeAction.Next, 0);
        else if (sender == Prune) Requested?.Invoke(TakeAction.Prune, 0);
        else if (sender == Favorite) Requested?.Invoke(TakeAction.Favorite, 0);
        else
        {
            var component = sender == Duration ? RetakeComponent.Duration
                : sender == Pitch ? RetakeComponent.Pitch
                : sender == Timbre ? RetakeComponent.Timbre
                : sender == PitchTimbre ? RetakeComponent.PitchAndTimbre : RetakeComponent.All;
            Requested?.Invoke(TakeAction.Create, (int)component);
        }
    }
}
