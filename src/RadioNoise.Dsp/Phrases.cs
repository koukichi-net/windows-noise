using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;

namespace RadioNoise.Dsp;

/// <summary>フレーズの分類。プリセットが組み合わせて選ぶ(仕様 6.3 節)。</summary>
[Flags]
public enum PhraseCategories
{
    None = 0,
    General = 1,
    Amateur = 2,
    Military = 4,
    Aviation = 8,
    All = General | Amateur | Military | Aviation,
}

/// <summary>他局の声に使う、無線の定型フレーズの音声(仕様 5.12 節)。作った後は変わらない。</summary>
public sealed class PhraseBank
{
    public const int SampleRate = 16000;
    public const string IndexFileName = "radio-phrases.json";

    private readonly short[][][] _clips;

    public PhraseBank(IEnumerable<(PhraseCategories Category, short[] Samples)> phrases)
    {
        var lists = new List<short[]>[BitOperations.PopCount((uint)PhraseCategories.All)];
        for (int i = 0; i < lists.Length; i++)
            lists[i] = [];
        foreach (var (category, samples) in phrases)
        {
            if (!BitOperations.IsPow2((int)category) || (category & PhraseCategories.All) == 0)
                throw new ArgumentException($"Unknown category: {category}");
            if (samples.Length > 0)
                lists[BitOperations.Log2((uint)category)].Add(samples);
        }
        _clips = [.. lists.Select(l => l.ToArray())];
    }

    public int Count => _clips.Sum(c => c.Length);

    internal int CategoryCount => _clips.Length;

    internal short[][] Clips(int category) => _clips[category];

    /// <summary>
    /// 一覧の JSON と、同じフォルダーの WAV を読む。読めない WAV は飛ばす。
    /// 一覧がないか、壊れているときは例外を投げる。
    /// </summary>
    public static PhraseBank Load(string directory)
    {
        using var index = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, IndexFileName)));
        var phrases = new List<(PhraseCategories, short[])>();
        foreach (var phrase in index.RootElement.GetProperty("phrases").EnumerateArray())
        {
            string id = phrase.GetProperty("id").GetString() ?? "";
            string path = Path.Combine(directory, Path.GetFileName(id) + ".wav");
            if (Enum.TryParse<PhraseCategories>(phrase.GetProperty("category").GetString(), true, out var category) &&
                File.Exists(path) && ReadWave(File.ReadAllBytes(path)) is { } samples)
                phrases.Add((category, samples));
        }
        return new PhraseBank(phrases);
    }

    /// <summary>16 kHz、16 ビット、モノラルの WAV を読む。それ以外の形式なら null。</summary>
    public static short[]? ReadWave(ReadOnlySpan<byte> file)
    {
        if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file[8..12].SequenceEqual("WAVE"u8))
            return null;
        bool supported = false;
        for (int position = 12; position + 8 <= file.Length;)
        {
            var id = file.Slice(position, 4);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(file[(position + 4)..]);
            position += 8;
            if (size > file.Length - position)
                return null;
            var body = file.Slice(position, (int)size);
            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                supported = BinaryPrimitives.ReadUInt16LittleEndian(body) == 1 &&
                    BinaryPrimitives.ReadUInt16LittleEndian(body[2..]) == 1 &&
                    BinaryPrimitives.ReadUInt32LittleEndian(body[4..]) == SampleRate &&
                    BinaryPrimitives.ReadUInt16LittleEndian(body[14..]) == 16;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!supported)
                    return null;
                var samples = new short[body.Length / 2];
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(body[(i * 2)..]);
                return samples;
            }
            position += (int)(size + (size & 1));
        }
        return null;
    }
}

/// <summary>分類ごとの山から、フレーズを 1 つずつ引く。引くときにメモリを確保しない。</summary>
internal sealed class PhraseDeck
{
    private readonly PhraseBank _bank;
    private readonly Rng _rng;
    private readonly int[][] _order;
    private readonly int[] _next;

    public PhraseDeck(PhraseBank bank, ulong seed)
    {
        _bank = bank;
        _rng = new Rng(seed);
        _next = new int[bank.CategoryCount];
        _order = new int[bank.CategoryCount][];
        for (int i = 0; i < _order.Length; i++)
        {
            _order[i] = [.. Enumerable.Range(0, bank.Clips(i).Length)];
            Shuffle(_order[i]);
        }
    }

    public bool HasAny(PhraseCategories categories) => CountIn(categories) > 0;

    /// <summary>次のフレーズ。選べる分類にフレーズがなければ null。</summary>
    public short[]? Draw(PhraseCategories categories)
    {
        int count = CountIn(categories);
        if (count == 0)
            return null;
        // 分類は、フレーズの数に比例した確率で選ぶ。
        int pick = Math.Min(count - 1, (int)(_rng.NextDouble() * count));
        int category = 0;
        for (; category < _order.Length; category++)
        {
            if (!Includes(categories, category))
                continue;
            pick -= _order[category].Length;
            if (pick < 0)
                break;
        }

        int[] order = _order[category];
        if (_next[category] == order.Length)
        {
            _next[category] = 0;
            int last = order[^1];
            Shuffle(order);
            // 山を作り直した境目で、同じフレーズを続けない。
            if (order.Length > 1 && order[0] == last)
                (order[0], order[^1]) = (order[^1], order[0]);
        }
        return _bank.Clips(category)[order[_next[category]++]];
    }

    private static bool Includes(PhraseCategories categories, int category) => ((int)categories >> category & 1) != 0;

    private int CountIn(PhraseCategories categories)
    {
        int count = 0;
        for (int i = 0; i < _order.Length; i++)
            if (Includes(categories, i))
                count += _order[i].Length;
        return count;
    }

    private void Shuffle(int[] order)
    {
        for (int i = order.Length - 1; i > 0; i--)
        {
            int j = Math.Min(i, (int)(_rng.NextDouble() * (i + 1)));
            (order[i], order[j]) = (order[j], order[i]);
        }
    }
}

/// <summary>全部の混信波で共有する、フレーズの選択の状態。</summary>
internal sealed class PhraseSource(ulong seed)
{
    /// <summary>再生速度と間の長さに使う。ほかの乱数の並びを変えないように分けてある。</summary>
    public Rng Rng { get; } = new(seed);

    public PhraseDeck? Deck { get; set; }

    public PhraseCategories Categories { get; set; }

    /// <summary>フレーズを使えるか。使えなければ疑似音声で代用する。</summary>
    public bool Available => Deck?.HasAny(Categories) == true;

    public short[]? Draw() => Deck?.Draw(Categories);
}

/// <summary>フレーズ 1 つを 48 kHz に上げながら読み、変調に使う音声にする。</summary>
internal sealed class PhraseVoice
{
    private const double SpeedSpread = 0.06;
    private const double Gain = 3.5;
    /// <summary>偏移(AM では変調度)に対するピークの割合。</summary>
    private const double Peak = 0.7;

    private readonly double _fs;
    private readonly Rng _rng;
    private readonly Butterworth _lowPass;
    private Biquad _highPass, _preEmphasis;
    private short[]? _clip;
    private double _position, _step;

    public PhraseVoice(double fs, Rng rng)
    {
        _fs = fs;
        _rng = rng;
        _highPass.SetHighPass(fs, 300, Math.Sqrt(0.5));
        _preEmphasis.SetEmphasis(fs, 300, 3000);
        _lowPass = Butterworth.LowPass(fs, 3000, 4);
    }

    public bool Playing => _clip is not null;

    public void Start(short[]? clip)
    {
        _clip = clip;
        _position = 0;
        _step = PhraseBank.SampleRate / _fs * _rng.Range(1 - SpeedSpread, 1 + SpeedSpread);
        _highPass.Reset();
        _preEmphasis.Reset();
        _lowPass.Reset();
    }

    public void Stop() => _clip = null;

    /// <summary>次のサンプル(ピークはおよそ 0.7)。流すものがなければ 0。</summary>
    public double Next(bool emphasis)
    {
        if (_clip is not { } clip)
            return 0;
        int index = (int)_position;
        if (index + 1 >= clip.Length)
        {
            _clip = null;
            return 0;
        }
        double x = (clip[index] + (clip[index + 1] - clip[index]) * (_position - index)) * (Gain / 32768);
        _position += _step;
        x = _highPass.Process(x);
        if (emphasis)
            x = _preEmphasis.Process(x);
        return Peak * _lowPass.Process(Math.Clamp(x, -1, 1));
    }
}
