using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using RynthV;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = new UTF8Encoding(false);
if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine("""
        RynthV C# · rynthv-synth <command> [options]
          inspect-voice   --voice PATH
          prepare-voice   --voice PATH
          plan-project    --project SONG.svp
          import-midi     --input SONG.mid --svp SONG.svp
          render-project  --project SONG.svp|SONG.mid --wav OUT.wav
          render-live     --project SONG.svp|SONG.mid --wav OUT.wav [--seek SECONDS]
          retake          --project SONG.svp --svp NEW.svp --action pitch|timbre|duration|both|all|select|like|unlike|prune
                          [--track 0] [--group 0] [--notes 0,1,2] [--take ID]
          render-score    --input SCORE.json --wav OUT.wav
          resolve-phone   --file 0 --tree 0 --language mandarin --phone a
          run-module      --file 0 --tree N --node N --input ARRAY.json [--channels N]
        Render options: --voice PATH --seed 5489 --pitch-mode natural|notes --pcm16
        Project options: --dictionary PATH --language mandarin
        Reports: --output REPORT.json (default stdout). Existing outputs are refused.
        """);
    return 0;
}
try
{
    var command = args[0];
    var allowed = new HashSet<string>(StringComparer.Ordinal) { "--output" };
    allowed.UnionWith(command switch
    {
        "inspect-voice" or "prepare-voice" => ["--voice"],
        "import-midi" => ["--input", "--svp"],
        "plan-project" => ["--project"],
        "render-score" => ["--input", "--wav", "--voice", "--seed", "--pitch-mode", "--pcm16"],
        "render-project" => ["--project", "--wav", "--voice", "--seed", "--pitch-mode", "--pcm16", "--dictionary", "--language"],
        "render-live" => ["--project", "--wav", "--voice", "--seed", "--pitch-mode", "--pcm16", "--dictionary", "--language", "--seek"],
        "retake" => ["--project", "--svp", "--track", "--group", "--notes", "--action", "--take"],
        "resolve-phone" => ["--voice", "--file", "--tree", "--language", "--phone"],
        "run-module" => ["--voice", "--file", "--tree", "--node", "--input", "--channels"],
        _ => throw new ArgumentException($"未知命令 {command}。用 --help 查看用法")
    });
    var values = new Dictionary<string, string>();
    for (int i = 1; i < args.Length; i++)
    {
        string key = args[i];
        if (!allowed.Remove(key)) throw new ArgumentException($"未知或重复的选项 {key}");
        if (key == "--pcm16") { values.Add(key, "true"); continue; }
        if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[i]))
            throw new ArgumentException($"选项 {key} 缺少值");
        values.Add(key, args[i]);
    }

    string Need(string key) => values.GetValueOrDefault(key) ?? throw new ArgumentException($"缺少参数 {key}");
    int Index(string key) => int.Parse(Need(key), NumberStyles.None);
    string? reportFile = values.GetValueOrDefault("--output");
    string Destination(string key)
    {
        string path = Need(key);
        if (Path.Exists(path)) throw new IOException($"输出已存在 {path}");
        if (key != "--output" && reportFile != null &&
            string.Equals(Path.GetFullPath(path), Path.GetFullPath(reportFile), StringComparison.OrdinalIgnoreCase))
            throw new IOException("文件输出路径和报告路径不能相同");
        return path;
    }
    if (reportFile != null) Destination("--output");
    var settings = command is "import-midi" or "plan-project" or "retake" ? new Settings() : Settings.Load();
    string bank = values.GetValueOrDefault("--voice", settings.Voice);
    var options = new RenderOptions(bank, values.GetValueOrDefault("--dictionary", settings.Dictionary),
        values.GetValueOrDefault("--language", settings.Language), values.GetValueOrDefault("--pitch-mode", settings.PitchMode),
        uint.Parse(values.GetValueOrDefault("--seed", "5489"), NumberStyles.None));
    bool pcm16 = values.ContainsKey("--pcm16");
    List<string> warnings = [];
    Project Load(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mid" or ".midi"
        ? Midi.Load(path, out warnings) : Storage.Load(path);

    object? inventory = null, preparation = null, plan = null, execution = null, phoneLookup = null;
    AudioReport? audio = null;
    using var cancel = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
    switch (command)
    {
        case "inspect-voice" or "prepare-voice":
            (inventory, preparation) = Diagnostics.Inspect(bank, command == "prepare-voice");
            break;
        case "plan-project":
            plan = Planner.Plan(Load(Need("--project")));
            break;
        case "import-midi":
            var project = Midi.Load(Need("--input"), out warnings);
            Storage.Save(Destination("--svp"), project);
            plan = Planner.Plan(project);
            break;
        case "render-score":
            audio = Synth.RenderScore(Need("--input"), options, Destination("--wav"), pcm16, cancel.Token);
            break;
        case "render-project":
            audio = Synth.Render(Load(Need("--project")), options, Destination("--wav"), pcm16, cancel.Token);
            break;
        case "render-live":
            (audio, execution) = StudioCommands.Stream(Load(Need("--project")), options, Destination("--wav"),
                pcm16, double.Parse(values.GetValueOrDefault("--seek", "0")), cancel.Token);
            break;
        case "retake":
            execution = StudioCommands.Retake(Storage.Load(Need("--project")), Destination("--svp"), Need("--action"), values);
            break;
        case "resolve-phone":
            phoneLookup = Diagnostics.Resolve(bank, Index("--file"), Index("--tree"), Need("--language"), Need("--phone"));
            break;
        case "run-module":
            execution = Diagnostics.Execute(bank, Index("--file"), Index("--tree"), Index("--node"),
                Need("--input"), values.ContainsKey("--channels") ? Index("--channels") : null);
            break;
    }

    string json = JsonSerializer.Serialize(new
    {
        schema = 2, engine = "RynthV.CSharp", voice = inventory, preparation, plan, execution,
        phone_lookup = phoneLookup, audio_generated = audio != null, audio, warnings
    }, new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true
    });
    if (reportFile == null) Console.WriteLine(json);
    else
    {
        using var output = new StreamWriter(new FileStream(reportFile, FileMode.CreateNew, FileAccess.Write));
        output.WriteLine(json);
    }
    return 0;
}
catch (OperationCanceledException) { return 130; }
catch (Exception e)
{
    Console.Error.WriteLine($"rynthv-synth: {e.Message}");
    return 1;
}
