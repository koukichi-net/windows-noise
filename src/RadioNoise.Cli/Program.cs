using System.Diagnostics;
using System.Globalization;
using RadioNoise.Cli;
using RadioNoise.Dsp;

const int SampleRate = 48000;
const int Block = 480;

try
{
    return args.FirstOrDefault() switch
    {
        "process" => ProcessFile(args[1..]),
        "presets" => ListPresets(),
        "testsignal" => WriteTestSignal(args[1..]),
        "bench" => Benchmark(args[1..]),
        _ => Usage(),
    };
}
catch (Exception e) when (e is ArgumentException or IOException or InvalidDataException or FormatException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static int Usage()
{
    Console.Error.WriteLine("""
        使い方:
          radionoise process --in voice.wav --out result.wav --preset "車載(走行中)"
                             [--seed 1] [--set signal=40] [--ptt 0.5-3.0,4.0-6.5] [--scenario Tunnel]
                             [--break-in 1.5,4.0]
          radionoise presets
          radionoise testsignal --out babble.wav [--seconds 10]
          radionoise bench [--seconds 60]
        """);
    return 2;
}

static Dictionary<string, List<string>> Options(string[] args, params string[] known)
{
    var result = new Dictionary<string, List<string>>();
    for (int i = 0; i < args.Length; i += 2)
    {
        if (!known.Contains(args[i]))
            throw new ArgumentException($"不明なオプション: {args[i]}");
        if (i + 1 >= args.Length)
            throw new ArgumentException($"{args[i]} に値がありません。");
        if (!result.TryGetValue(args[i], out var values))
            result[args[i]] = values = [];
        values.Add(args[i + 1]);
    }
    return result;
}

static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

static int ProcessFile(string[] args)
{
    var options = Options(args, "--in", "--out", "--preset", "--seed", "--set", "--ptt", "--scenario", "--break-in");
    string Required(string name) => options.TryGetValue(name, out var v) ? v[^1] : throw new ArgumentException($"{name} が必要です。");

    var parameters = RadioParameters.Default;
    if (options.TryGetValue("--preset", out var preset))
        parameters = (Preset.Find(preset[^1]) ?? throw new ArgumentException($"プリセットがありません: {preset[^1]}")).Parameters;
    foreach (string set in options.GetValueOrDefault("--set", []))
    {
        var pair = set.Split('=', 2);
        if (pair.Length != 2)
            throw new ArgumentException($"--set は 名前=値 の形で指定します: {set}");
        parameters = ParameterCatalog.Apply(parameters, pair[0], pair[1]);
    }

    var ptt = new List<(double Start, double End)>();
    if (options.TryGetValue("--ptt", out var ranges))
    {
        foreach (string range in ranges[^1].Split(','))
        {
            var ends = range.Split('-');
            if (ends.Length != 2)
                throw new ArgumentException($"--ptt は 開始-終了 の形で指定します: {range}");
            ptt.Add((Number(ends[0]), Number(ends[1])));
        }
        parameters = parameters with { Keying = KeyingMode.PttHold };
    }

    var (input, rate) = WavFile.Read(Required("--in"));
    if (rate != SampleRate)
    {
        var converted = new float[RateConverter.MaxOutput(input.Length, rate, SampleRate)];
        int count = new RateConverter(rate, SampleRate).Convert(input, converted);
        input = converted[..count];
    }

    ulong seed = options.TryGetValue("--seed", out var s) ? ulong.Parse(s[^1], CultureInfo.InvariantCulture) : 1;
    var processor = new RadioProcessor(SampleRate, seed);
    processor.SetPhraseBank(LoadPhrases());
    processor.SetParameters(parameters);
    processor.Reset();
    if (options.TryGetValue("--scenario", out var scenario))
    {
        if (!Enum.TryParse<ScenarioId>(scenario[^1], true, out var id) || !Enum.IsDefined(id))
            throw new ArgumentException($"シナリオ: {string.Join(", ", Enum.GetNames<ScenarioId>())}");
        processor.StartScenario(id);
    }

    // 他局が割り込む時刻(秒)
    var breakIns = new Queue<double>(options.TryGetValue("--break-in", out var times)
        ? times[^1].Split(',').Select(Number).Order()
        : []);

    // 終了音とテールが入るよう、末尾に無音を足す。
    var padded = new float[input.Length + (int)(SampleRate * (2 + parameters.VoxHoldMs / 1000))];
    input.CopyTo(padded, 0);
    var output = new float[padded.Length];
    for (int n = 0; n < padded.Length; n += Block)
    {
        int length = Math.Min(Block, padded.Length - n);
        double time = n / (double)SampleRate;
        while (breakIns.Count > 0 && time >= breakIns.Peek())
        {
            breakIns.Dequeue();
            processor.TriggerDoubling();
        }
        processor.SetPttPressed(ptt.Any(r => time >= r.Start && time < r.End));
        processor.Process(padded.AsSpan(n, length), output.AsSpan(n, length));
    }
    WavFile.Write(Required("--out"), output);
    return 0;
}

static PhraseBank LoadPhrases() => PhraseBank.Load(Path.Combine(AppContext.BaseDirectory, "phrases"));

static int ListPresets()
{
    foreach (var p in Preset.BuiltIn)
        Console.WriteLine($"{p.Id,-10} {p.Parameters.Mode,-8} 信号 {p.Parameters.Signal,3}  {p.NameJa} / {p.NameEn}");
    return 0;
}

static int WriteTestSignal(string[] args)
{
    var options = Options(args, "--out", "--seconds");
    if (!options.TryGetValue("--out", out var path))
        throw new ArgumentException("--out が必要です。");
    double seconds = options.TryGetValue("--seconds", out var v) ? Number(v[^1]) : 10;
    if (seconds is not (> 0 and <= 3600))
        throw new ArgumentException("--seconds は 0 より大きく 3600 以下で指定します。");
    var signal = new float[(int)(seconds * SampleRate)];
    new PseudoVoice(SampleRate).Fill(signal);
    WavFile.Write(path[^1], signal);
    return 0;
}

// 信号処理の負荷を、1 コアに対する割合で表示する。
static int Benchmark(string[] args)
{
    var options = Options(args, "--seconds");
    double seconds = options.TryGetValue("--seconds", out var v) ? Number(v[^1]) : 60;
    int blocks = (int)(seconds * SampleRate / Block);
    var voice = new float[blocks * Block];
    new PseudoVoice(SampleRate).Fill(voice);
    var output = new float[Block];
    var phrases = LoadPhrases();

    void Measure(string name, RadioParameters p, bool silent)
    {
        var processor = new RadioProcessor(SampleRate, 1);
        processor.SetPhraseBank(phrases);
        processor.SetParameters(p);
        processor.Reset();
        for (int i = 0; i < 300; i++)
            processor.Process(silent ? new float[Block] : voice.AsSpan(i % blocks * Block, Block), output);
        var zero = new float[Block];
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < blocks; i++)
            processor.Process(silent ? zero : voice.AsSpan(i * Block, Block), output);
        double elapsed = watch.Elapsed.TotalSeconds;
        Console.WriteLine($"{elapsed / seconds * 100,6:F2} %  {seconds / elapsed,7:F0} 倍速  {name}");
    }

    Console.WriteLine("1コア比  速度        条件");
    Measure("JIT の準備", RadioParameters.Default with { Keying = KeyingMode.Always }, false);
    Measure("待機中(VOX、無音)", RadioParameters.Default, true);
    foreach (var p in Preset.BuiltIn)
        Measure($"送信中 {p.NameJa}", p.Parameters with { Keying = KeyingMode.Always }, false);
    return 0;
}
