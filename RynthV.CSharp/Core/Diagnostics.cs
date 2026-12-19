using System.Diagnostics;
using System.Text.Json;
using OpenSV;
using static OpenSV.Guard;

namespace RynthV;

internal static class Diagnostics
{
    private static readonly string[] Names = ["acoustic", "duration", "vocoder"];

    private static Model Tree(VoiceFiles files, int file, int tree)
    {
        Require(file == 0 && tree is >= 0 and <= 2, "请选择文件 0 的模型树 0、1 或 2");
        return Model.Parse(tree switch { 0 => files.Acoustic, 1 => files.Duration, _ => files.Vocoder });
    }

    public static (object Inventory, object? Prepared) Inspect(string path, bool prepare)
    {
        var timer = Stopwatch.StartNew();
        string resolved = Synth.VoicePath(path);
        var files = VoiceFiles.Read(resolved);
        var trees = Names.Select((name, index) =>
        {
            var model = Tree(files, 0, index);
            return new
            {
                tree_index = index, name, model.Version, root = model.Nodes[0].Kind, node_count = model.Nodes.Length,
                modules = model.Nodes.Select((node, i) => new { node_index = i, node.Kind })
                    .Where(n => n.Kind.StartsWith("mod", StringComparison.Ordinal) ||
                        n.Kind is "_gnc1v0" or "_ncwnv0").ToArray()
            };
        }).ToArray();
        var inventory = new { path = resolved, file_index = 0, trees, voice_load_ms = timer.ElapsedMilliseconds };
        if (!prepare) return (inventory, null);
        timer.Restart();
        var voice = Voice.Load(files);
        return (inventory, new
        {
            sample_rate = voice.Vocoder.SampleRate, preparation_ms = timer.ElapsedMilliseconds,
            languages = voice.Acoustic.Features.Sets.Select(s => new { s.Name, phones = s.Symbols.Length })
        });
    }

    public static object Resolve(string path, int file, int tree, string language, string token)
    {
        var model = Tree(VoiceFiles.Read(Synth.VoicePath(path)), file, tree);
        var sets = model.Nodes.Select((n, i) => (n, i)).Where(entry => entry.n.Kind == "_psv2")
            .Select(entry => PhoneSet.Load(model, entry.i)).DistinctBy(set => set.Name).ToArray();
        var set = sets[PhoneSet.LanguageIndex(sets, language)];
        int index = set.Index(token);
        return new
        {
            file_index = file, tree_index = tree, language, token, phoneset = set.Name,
            phone_index = index, category = set.Categories[index], unified = set.Unified[index]
        };
    }

    private static int? Channels(Model model, int index)
    {
        var node = model.Nodes[index];
        return node.Kind switch
        {
            "modm0" or "modl6" when node.Children.Length > 0 => Channels(model, node.Children[0]),
            "modl0" or "modl1" or "modl3" =>
                model.Matrix(node.Children.First(i => model.Nodes[i].Kind != "prim1")).Cols,
            "_ncwnv0" or "_gnc1v0" => checked((int)Model.U32At(node.Payload, 0)),
            _ => null
        };
    }

    public static object Execute(string path, int file, int tree, int node, string input, int? channels)
    {
        Require(new FileInfo(input).Length <= 16 * 1024 * 1024, "模块输入不能超过 16 MiB");
        float[]? data = JsonSerializer.Deserialize<float[]>(File.ReadAllText(input));
        Require(data is { Length: > 0 }, "输入须为非空一维 JSON 浮点数组");
        var model = Tree(VoiceFiles.Read(Synth.VoicePath(path)), file, tree);
        Require((uint)node < model.Nodes.Length, "模块索引越界");
        var timer = Stopwatch.StartNew();
        var network = Network.Load(model, node);
        int width = channels ?? Channels(model, node) ?? data.Length;
        Require(width > 0 && data.Length % width == 0, "输入元素数必须是通道数的整数倍");
        var y = network.Run(new Tensor(data.Length / width, width, data));
        return new
        {
            file_index = file, tree_index = tree, node_index = node, input_elements = data.Length,
            output_elements = y.Data.Length, output_channels = y.Channels, output_frames = y.Frames,
            execution_ms = timer.ElapsedMilliseconds, output = y.Data
        };
    }
}
