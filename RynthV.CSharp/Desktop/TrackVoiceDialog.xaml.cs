using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace RynthV.Desktop;

public partial class TrackVoiceDialog : Window
{
    private readonly Settings defaults;
    private readonly TrackVoice? previous;
    private string voice;
    private string? dictionary;
    internal TrackVoice? Result { get; private set; }

    internal TrackVoiceDialog(Track track, Settings settings, ComboBox languages)
    {
        InitializeComponent();
        defaults = settings;
        previous = track.SingingVoice;
        voice = previous?.Voice ?? settings.Voice;
        dictionary = previous?.Dictionary;
        TrackLabel.Text = track.Name;
        GlobalLabel.Text = $"全局声库 · {NameOrEmpty(settings.Voice)}";
        GlobalLabel.ToolTip = settings.Voice;
        Reset.IsEnabled = previous != null;
        var selected = (ComboBoxItem)languages.SelectedItem;
        Languages.Items.Add(new ComboBoxItem { Content = $"跟随全局 · {selected.Content}", Tag = "" });
        foreach (ComboBoxItem item in languages.Items)
            Languages.Items.Add(new ComboBoxItem { Content = item.Content, Tag = item.Tag });
        Languages.SelectedValue = previous?.Language ?? "";
        if (Languages.SelectedIndex < 0 && previous?.Language is { } other)
            Languages.SelectedIndex = Languages.Items.Add(new ComboBoxItem { Content = other, Tag = other });
        RefreshNames();
    }

    private static string NameOrEmpty(string path) => path.Length == 0 ? "未设置" : Path.GetFileName(path);

    private void RefreshNames()
    {
        VoiceName.Text = voice.Length == 0 ? "请选择声库文件或解码模型目录" : Path.GetFileName(voice);
        VoiceName.ToolTip = voice;
        DictionaryName.Text = dictionary switch
        {
            null => $"跟随全局 · {NameOrEmpty(defaults.Dictionary)}",
            "" => "仅手填音素",
            _ => Path.GetFileName(dictionary)
        };
        DictionaryName.ToolTip = dictionary ?? defaults.Dictionary;
        Apply.IsEnabled = !string.IsNullOrWhiteSpace(voice);
    }

    private void Pick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string action } || MainWindow.PickResource(this, action) is not { } path) return;
        if (action is "Voice" or "VoiceFolder") voice = path;
        else dictionary = path;
        RefreshNames();
    }

    private void InheritDictionary(object sender, RoutedEventArgs e)
    {
        dictionary = null;
        RefreshNames();
    }

    private void UseGlobal(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Accept(object sender, RoutedEventArgs e)
    {
        Result = previous ?? new TrackVoice();
        Result.Voice = voice;
        Result.Dictionary = dictionary;
        Result.Language = Languages.SelectedValue is string { Length: > 0 } language ? language : null;
        DialogResult = true;
    }
}
