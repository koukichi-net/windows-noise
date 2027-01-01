using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace RadioNoise.Dsp;

public enum PcmFormat { Float32, Int16, Int24, Int32 }

/// <summary>デバイスの形式と内部形式(モノラル float)の変換。</summary>
public static class PcmConverter
{
    public static int BytesPerSample(PcmFormat format) => format switch
    {
        PcmFormat.Int16 => 2,
        PcmFormat.Int24 => 3,
        _ => 4,
    };

    /// <summary>全チャネルの平均でモノラルにする。</summary>
    public static void ToMono(ReadOnlySpan<byte> source, PcmFormat format, int channels, Span<float> mono)
    {
        if (format == PcmFormat.Float32)
        {
            var samples = MemoryMarshal.Cast<byte, float>(source);
            for (int i = 0, n = 0; i < mono.Length; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++)
                    sum += samples[n++];
                mono[i] = sum / channels;
            }
            return;
        }

        int size = BytesPerSample(format);
        for (int i = 0, n = 0; i < mono.Length; i++)
        {
            float sum = 0;
            for (int c = 0; c < channels; c++, n += size)
                sum += ReadInteger(source[n..], format);
            mono[i] = sum / channels;
        }
    }

    private static float ReadInteger(ReadOnlySpan<byte> s, PcmFormat format) => format switch
    {
        PcmFormat.Int16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
        PcmFormat.Int24 => ((s[0] << 8) | (s[1] << 16) | (s[2] << 24)) / 2147483648f,
        _ => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
    };

    /// <summary>全チャネルに同じ内容を書く。</summary>
    public static void FromMono(ReadOnlySpan<float> mono, PcmFormat format, int channels, float gain, Span<byte> destination)
    {
        if (format == PcmFormat.Float32)
        {
            var samples = MemoryMarshal.Cast<byte, float>(destination);
            int n = 0;
            foreach (float x in mono)
                for (int c = 0; c < channels; c++)
                    samples[n++] = x * gain;
            return;
        }

        int size = BytesPerSample(format), offset = 0;
        foreach (float x in mono)
        {
            double y = Math.Clamp(x * gain, -1f, 1f);
            for (int c = 0; c < channels; c++, offset += size)
            {
                var d = destination[offset..];
                switch (format)
                {
                    case PcmFormat.Int16:
                        BinaryPrimitives.WriteInt16LittleEndian(d, (short)Math.Round(y * 32767));
                        break;
                    case PcmFormat.Int24:
                        int v = (int)Math.Round(y * 8388607);
                        d[0] = (byte)v;
                        d[1] = (byte)(v >> 8);
                        d[2] = (byte)(v >> 16);
                        break;
                    default:
                        BinaryPrimitives.WriteInt32LittleEndian(d, (int)Math.Round(y * 2147483647));
                        break;
                }
            }
        }
    }
}
