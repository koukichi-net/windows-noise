using System.Buffers.Binary;
using System.Text;

namespace RadioNoise.Cli;

/// <summary>WAV の読み書き。16 ビット PCM と 32 ビット float に対応する。</summary>
internal static class WavFile
{
    public static (float[] Mono, int SampleRate) Read(string path)
    {
        var data = File.ReadAllBytes(path);
        if (data.Length < 12 || Encoding.ASCII.GetString(data, 0, 4) != "RIFF" || Encoding.ASCII.GetString(data, 8, 4) != "WAVE")
            throw new InvalidDataException($"{path}: WAV ファイルではありません。");

        int format = 0, channels = 0, rate = 0, bits = 0;
        int position = 12;
        while (position + 8 <= data.Length)
        {
            string id = Encoding.ASCII.GetString(data, position, 4);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 4));
            int start = position + 8;
            int available = (int)Math.Min(size, data.Length - start);
            if (id == "fmt " && available >= 16)
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + 2));
                rate = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start + 4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + 14));
                // WAVE_FORMAT_EXTENSIBLE は、サブフォーマットの先頭 2 バイトが実際の形式。
                if (format == 0xFFFE && available >= 26)
                    format = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(start + 24));
            }
            else if (id == "data")
            {
                bool pcm16 = format == 1 && bits == 16, float32 = format == 3 && bits == 32;
                if (channels <= 0 || rate <= 0 || (!pcm16 && !float32))
                    throw new InvalidDataException($"{path}: 16 ビット PCM か 32 ビット float だけに対応しています。");
                int frame = channels * bits / 8;
                var mono = new float[available / frame];
                for (int i = 0; i < mono.Length; i++)
                {
                    float sum = 0;
                    for (int c = 0; c < channels; c++)
                    {
                        var sample = data.AsSpan(start + i * frame + c * bits / 8);
                        sum += pcm16
                            ? BinaryPrimitives.ReadInt16LittleEndian(sample) / 32768f
                            : BinaryPrimitives.ReadSingleLittleEndian(sample);
                    }
                    mono[i] = sum / channels;
                }
                return (mono, rate);
            }
            long next = start + size + (size & 1);
            if (next > data.Length)
                break;
            position = (int)next;
        }
        throw new InvalidDataException($"{path}: 音声データがありません。");
    }

    public static void Write(string path, ReadOnlySpan<float> mono, int sampleRate = 48000)
    {
        using var writer = new BinaryWriter(File.Create(path));
        int bytes = mono.Length * 2;
        writer.Write("RIFF"u8);
        writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);
        foreach (float x in mono)
            writer.Write((short)Math.Round(Math.Clamp(x, -1f, 1f) * 32767));
    }
}
