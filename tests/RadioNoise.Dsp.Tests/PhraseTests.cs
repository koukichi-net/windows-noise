using System.Text.Json;
using static RadioNoise.Dsp.Tests.Signals;

namespace RadioNoise.Dsp.Tests;

/// <summary>他局の声(T34 から T37)。</summary>
public class PhraseTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "phrases");

    /// <summary>1 kHz の正弦波だけのフレーズ集。</summary>
    internal static PhraseBank ToneBank(int count = 1, double seconds = 1) => new(
        Enumerable.Range(0, count).Select(_ => (PhraseCategories.General,
            Enumerable.Range(0, (int)(seconds * PhraseBank.SampleRate))
                .Select(i => (short)(8000 * Math.Sin(2 * Math.PI * 1000 * i / PhraseBank.SampleRate))).ToArray())));

    /// <summary>10 ms ごとに、1 kHz 付近の音が聞こえるかを調べる。</summary>
    private static bool[] Heard(float[] y) =>
        [.. y.Chunk(480).Select(c => Enumerable.Range(0, 7).Max(i => Amplitude(c, 940 + 20 * i)) > 0.1)];

    private static RadioProcessor WithBank(RadioParameters p, PhraseBank bank, ulong seed = 1)
    {
        var processor = Create(p, seed);
        processor.SetPhraseBank(bank);
        return processor;
    }

    private static InterfererSettings BreakIn => new(InterfererKind.VoiceFm, -10, 0);

    [Fact]
    public void T34_PlaysOnePhrase()
    {
        for (ulong seed = 1; seed <= 5; seed++)
        {
            var processor = WithBank(Base, ToneBank(), seed);
            Run(processor, Silence(0.5));
            processor.Channel.EventInterferer.Trigger(BreakIn, ModeSpec.For(RadioMode.FmWide), 0, 0.2);
            var y = Run(processor, Silence(3));
            Assert.InRange(PeakHz(y.Part(0.1, 0.9), 300, 3000), 940, 1060);
            Assert.InRange(Heard(y).Count(h => h) / 100.0, 0.9, 1.1);
            Assert.False(processor.Channel.EventInterferer.Active);
        }
    }

    [Fact]
    public void ButtonPlaysOnePhraseToTheEnd()
    {
        var processor = WithBank(Base with { Keying = KeyingMode.PttHold, DoublingDuDb = -6 }, ToneBank(1, 2.5));
        processor.TriggerDoubling();
        var y = Run(processor, Silence(5));
        Assert.Contains(y.Part(2, 2.3).ToArray(), x => x != 0);
        Assert.All(y.Part(3.2, 5).ToArray(), x => Assert.Equal(0, x));
    }

    [Fact]
    public void SsbBreakInKeepsThePitch()
    {
        // 搬送波の「ピー」は出ず、声の高さのずれは再生速度と合わせて ±210 Hz に収まる。
        for (ulong seed = 1; seed <= 8; seed++)
        {
            var processor = WithBank(Base with { Mode = RadioMode.Ssb, DoublingDuDb = -6 }, ToneBank(1, 2), seed);
            processor.SetDoublingPressed(true);
            var y = Run(processor, Silence(1.5));
            Assert.InRange(PeakHz(y.Part(0.3, 1.5), 300, 2700), 790, 1210);
        }
    }

    [Fact]
    public void BreakInDoesNotFadeOut()
    {
        // 割り込む局の強さの揺れは、平均から 10 dB 以内に収まる。
        for (ulong seed = 1; seed <= 5; seed++)
        {
            var processor = WithBank(Base with { Mode = RadioMode.Am, DopplerHz = 5 }, ToneBank(1, 5), seed);
            processor.SetDoublingPressed(true);
            var doubling = processor.Channel.DoublingInterferer;
            double lowest = double.MaxValue, sum = 0;
            int count = 0;
            Run(processor, Silence(4), after: n =>
            {
                if (n < 4800)
                    return;
                lowest = Math.Min(lowest, doubling.FadePower);
                sum += doubling.FadePower;
                count++;
            });
            Assert.True(lowest > sum / count / 10, $"{lowest:F3} / {sum / count:F3}");
        }
    }

    [Fact]
    public void HoldingTheKeyRepeatsPhrases()
    {
        var processor = WithBank(Base with { Keying = KeyingMode.PttHold }, ToneBank(3, 0.6));
        processor.SetDoublingPressed(true);
        var doubling = processor.Channel.DoublingInterferer;
        var keyed = new List<bool>();
        Run(processor, Silence(6), after: _ => keyed.Add(doubling.I != 0 || doubling.Q != 0));
        int starts = Enumerable.Range(1, keyed.Count - 1).Count(i => keyed[i] && !keyed[i - 1]);
        Assert.InRange(starts, 3, 6);

        processor.SetDoublingPressed(false);
        Run(processor, Silence(0.1));
        Assert.False(doubling.Active);
    }

    [Fact]
    public void InterferersPauseBetweenPhrases()
    {
        var p = Base with { Interferer1 = new() { Kind = InterfererKind.VoiceFm, DesiredToUndesiredDb = -10 } };
        var processor = WithBank(p, ToneBank(3, 1));
        var keyed = new List<bool>();
        Run(processor, Silence(40), after: _ => keyed.Add(processor.Channel.Interferer1.I != 0));
        var gaps = new List<int>();
        for (int i = 0, gap = 0; i < keyed.Count; i++)
        {
            if (keyed[i] && gap > 0)
                gaps.Add(gap);
            gap = keyed[i] ? 0 : gap + 1;
        }
        Assert.InRange(gaps.Count, 5, 20);
        Assert.All(gaps, g => Assert.InRange(g, 98, 602));
    }

    [Fact]
    public void IntermittentInterfererFinishesItsPhrase()
    {
        var p = Base with
        {
            Interferer1 = new()
            {
                Kind = InterfererKind.VoiceFm, Intermittent = true, MeanOnSeconds = 0.1, MeanOffSeconds = 0.5,
            },
        };
        var processor = WithBank(p, ToneBank(3, 1));
        var lengths = new List<int>();
        int length = 0;
        Run(processor, Silence(30), after: _ =>
        {
            if (processor.Channel.Interferer1.I != 0)
                length++;
            else if (length > 0)
            {
                lengths.Add(length);
                length = 0;
            }
        });
        Assert.NotEmpty(lengths);
        Assert.All(lengths, n => Assert.InRange(n, 92, 109));
    }

    [Fact]
    public void T35_Selection()
    {
        var clips = Enumerable.Range(1, 10).Select(i => new short[i]).ToArray();
        var bank = new PhraseBank(clips.Select(c => (PhraseCategories.Amateur, c)));
        int[] Draw(ulong seed)
        {
            var deck = new PhraseDeck(bank, seed);
            return [.. Enumerable.Range(0, 100).Select(_ => deck.Draw(PhraseCategories.All)!.Length)];
        }

        for (ulong seed = 1; seed <= 50; seed++)
        {
            var drawn = Draw(seed);
            Assert.DoesNotContain(Enumerable.Range(1, 99), i => drawn[i] == drawn[i - 1]);
            foreach (var block in drawn.Chunk(10))
                Assert.Equal(Enumerable.Range(1, 10), block.Order());
            Assert.Equal(drawn, Draw(seed));
        }
        Assert.NotEqual(Draw(1), Draw(2));
    }

    [Fact]
    public void CategoriesAreChosenByPhraseCount()
    {
        var bank = new PhraseBank(Enumerable.Range(0, 40).Select(i =>
            (i < 30 ? PhraseCategories.General : i < 39 ? PhraseCategories.Military : PhraseCategories.Aviation,
                new short[i < 30 ? 1 : i < 39 ? 2 : 3])));
        var deck = new PhraseDeck(bank, 1);
        var drawn = Enumerable.Range(0, 4000).Select(_ => deck.Draw(PhraseCategories.General | PhraseCategories.Military)!.Length).ToArray();
        Assert.InRange(drawn.Count(n => n == 2) / 4000.0, 0.20, 0.26);
        Assert.DoesNotContain(3, drawn);
        Assert.Null(deck.Draw(PhraseCategories.Amateur));
    }

    [Fact]
    public void T36_FallsBackToPseudoVoice()
    {
        var p = Base with { Interferer1 = new() { Kind = InterfererKind.VoiceFm, DesiredToUndesiredDb = -10 } };
        var expected = Run(p, Silence(3));
        Assert.True(RmsDb(expected.Part(0.5, 3)) > -40);

        // 空のフレーズ集、空の分類、設定でオフのどれでも、フレーズ集なしと同じ音になる。
        var general = ToneBank();
        Assert.Equal(expected, Run(WithBank(p, new PhraseBank([])), Silence(3)));
        Assert.Equal(expected, Run(WithBank(p with { PresetPhrases = PhraseCategories.Aviation }, general), Silence(3)));
        Assert.Equal(expected, Run(WithBank(p with { OtherVoices = OtherVoices.Pseudo }, general), Silence(3)));
        Assert.NotEqual(expected, Run(WithBank(p, general), Silence(3)));
    }

    [Fact]
    public void T37_BundledPhrases()
    {
        using var index = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Folder, PhraseBank.IndexFileName)));
        var phrases = index.RootElement.GetProperty("phrases").EnumerateArray().ToArray();
        string[] forbidden = ["メーデー", "緊急", "火災", "救急", "110", "119", "遭難"];
        foreach (var phrase in phrases)
        {
            string id = phrase.GetProperty("id").GetString()!, text = phrase.GetProperty("text").GetString()!;
            Assert.DoesNotContain(forbidden, text.Contains);
            var samples = PhraseBank.ReadWave(File.ReadAllBytes(Path.Combine(Folder, id + ".wav")));
            Assert.True(samples is not null, id);
            Assert.InRange(samples.Length / (double)PhraseBank.SampleRate, 0.5, 6);
            Assert.InRange(RmsDb(samples.Select(s => s / 32768f).ToArray()), -22, -18);
        }
        Assert.Equal(phrases.Length, PhraseBank.Load(Folder).Count);
        Assert.Equal(phrases.Length, Directory.GetFiles(Folder, "*.wav").Length);
        Assert.True(File.Exists(Path.Combine(Folder, "LICENSE.txt")));
    }

    [Fact]
    public void EveryPresetHasPhrases()
    {
        var deck = new PhraseDeck(PhraseBank.Load(Folder), 1);
        foreach (var preset in Preset.BuiltIn)
            Assert.True(deck.HasAny(preset.Parameters.ActivePhrases), preset.Id);
    }

    [Fact]
    public void BrokenWavesAreRejected()
    {
        var file = File.ReadAllBytes(Path.Combine(Folder, "g01.wav"));
        Assert.NotNull(PhraseBank.ReadWave(file));
        Assert.Null(PhraseBank.ReadWave(file.AsSpan(0, file.Length / 2)));
        Assert.Null(PhraseBank.ReadWave([]));
        file[24] ^= 1; // 標本化周波数
        Assert.Null(PhraseBank.ReadWave(file));
    }

    [Theory]
    [InlineData("aviation", PhraseCategories.Aviation)]
    [InlineData("cb", PhraseCategories.General | PhraseCategories.Amateur)]
    [InlineData("user:mine", PhraseCategories.General)]
    public void OldSettingsGetThePresetCategories(string preset, PhraseCategories expected)
    {
        var loaded = SettingsSerializer.DeserializeSettings(
            $$"""{"schemaVersion": 1, "preset": "{{preset}}", "parameters": {"signal": 60} }""")!;
        Assert.Equal(expected, loaded.Parameters.PresetPhrases);
        Assert.Equal(AppSettings.CurrentSchema, loaded.SchemaVersion);
    }

    [Fact]
    public void UserCanChooseCategories()
    {
        var p = RadioParameters.Default with { PresetPhrases = PhraseCategories.Military, PhraseAviation = false };
        Assert.Equal(PhraseCategories.Military, p.ActivePhrases);
        Assert.Equal(PhraseCategories.All & ~PhraseCategories.Aviation, (p with { PhrasesFollowPreset = false }).ActivePhrases);
        Assert.Equal(PhraseCategories.None, (p with { OtherVoices = OtherVoices.Pseudo }).ActivePhrases);
    }
}
