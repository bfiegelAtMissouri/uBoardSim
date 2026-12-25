// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Microsoft's Multiple Channel Audio Data and WAVE Files.

using System.Buffers.Binary;

namespace UBoardSim.Components.Sound;

/// <summary>The sound in a WAV file, its channels mixed to one, from -1 to 1.</summary>
public sealed class SoundFile
{
    private readonly float[] samples;

    private SoundFile(float[] samples, int rate) => (this.samples, Rate) = (samples, rate);

    public int Rate { get; }

    public double Seconds => (double)samples.Length / Rate;

    /// <summary>The sound at a time; the file repeats.</summary>
    public double At(double seconds)
    {
        double place = Math.Max(0, seconds) * Rate % samples.Length;
        int index = Math.Min((int)place, samples.Length - 1);
        double next = samples[index + 1 < samples.Length ? index + 1 : 0];
        return samples[index] + (next - samples[index]) * (place - index);
    }

    /// <exception cref="FormatException">The bytes are not a WAV file of plain samples.</exception>
    public static SoundFile FromWav(ReadOnlySpan<byte> file)
    {
        if (12 > file.Length || !file[..4].SequenceEqual("RIFF"u8) || !file[8..12].SequenceEqual("WAVE"u8))
        {
            throw new FormatException("It is not a WAV file.");
        }
        int format = 0, channels = 0, rate = 0, bits = 0;
        for (int at = 12; file.Length >= at + 8;)
        {
            var name = file.Slice(at, 4);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(file[(at + 4)..]);
            var chunk = file.Slice(at + 8, (int)Math.Min(size, file.Length - at - 8));
            if (name.SequenceEqual("fmt "u8) && 16 <= chunk.Length)
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(chunk);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(chunk[14..]);
                const int Extensible = 0xFFFE;
                if (Extensible == format && 26 <= chunk.Length) format = BinaryPrimitives.ReadUInt16LittleEndian(chunk[24..]);
            }
            else if (name.SequenceEqual("data"u8))
            {
                return new SoundFile(Samples(chunk, format, channels, rate, bits), rate);
            }
            long next = at + 8 + size + (size & 1);
            if (file.Length < next) break;
            at = (int)next;
        }
        throw new FormatException("The WAV file has no sound in it.");
    }

    private static float[] Samples(ReadOnlySpan<byte> data, int format, int channels, int rate, int bits)
    {
        const int Pcm = 1, Float = 3;
        if ((Pcm != format || bits is not (8 or 16 or 24 or 32)) && (Float != format || 32 != bits))
        {
            throw new FormatException("The WAV file is compressed; save it as plain PCM samples.");
        }
        int width = bits / 8;
        if (1 > channels || 1 > rate || width * channels > data.Length) throw new FormatException("The WAV file has no sound in it.");
        var samples = new float[data.Length / (width * channels)];
        for (int i = 0; samples.Length > i; ++i)
        {
            double sum = 0;
            for (int channel = 0; channels > channel; ++channel)
            {
                var value = data.Slice((i * channels + channel) * width, width);
                sum += (format, width) switch
                {
                    (Float, _) => BinaryPrimitives.ReadSingleLittleEndian(value),
                    (_, 1) => (value[0] - 128) / 128.0, // 8-bit samples have no sign
                    (_, 2) => BinaryPrimitives.ReadInt16LittleEndian(value) / 32768.0,
                    (_, 3) => (value[0] << 8 | value[1] << 16 | value[2] << 24) / 2147483648.0,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(value) / 2147483648.0,
                };
            }
            double mean = sum / channels;
            samples[i] = double.IsFinite(mean) ? (float)Math.Clamp(mean, -1, 1) : 0;
        }
        return samples;
    }
}
