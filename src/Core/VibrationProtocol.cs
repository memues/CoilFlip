using System;
using System.Buffers.Binary;
using System.IO;

namespace OrbitSoundCapture;

/// <summary>One OVB1 stream from a 12-bit analog accelerometer input at 4 kHz.</summary>
public sealed class VibrationProtocol
{
    public const string Info = "OVB1 4000 80\n";
    public const int SampleRate = 4000;
    public const int BlockSize = 80;
    public const int HeaderSize = 12;
    public const int MaxFrameSize = HeaderSize + 2 * BlockSize + 4;
    private const int Ratio = 48_000 / SampleRate;
    private static readonly double Pole = Math.Exp(-Math.Tau * 18 / SampleRate);
    private readonly ushort[] samples;
    private int previous;
    private double filtered;

    public bool Finished { get; private set; }
    public int Count { get; private set; }

    /// <summary>Copy the validated prefix after the reader has stopped, including a partial capture.</summary>
    public ushort[] Snapshot() => samples[..Count];

    public VibrationProtocol(int milliseconds)
    {
        if (milliseconds is < 20 or > 60_000 || milliseconds % 20 != 0)
            throw new ArgumentOutOfRangeException(nameof(milliseconds),
                "Choose a duration from 20 to 60,000 ms in steps of 20 ms.");
        samples = new ushort[milliseconds / 20 * BlockSize];
    }

    public static int FrameLength(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderSize || !header.StartsWith("OVB1"u8))
            throw new InvalidDataException("Invalid vibration data header.");
        int size = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        if (size is not (0 or BlockSize))
            throw new InvalidDataException("Invalid sample count in the vibration packet.");
        return HeaderSize + 2 * size + 4;
    }

    /// <summary>Emit exactly 960 floats per valid data frame. Only the final success frame emits an empty array.</summary>
    public float[] Accept(ReadOnlySpan<byte> frame)
    {
        if (Finished) throw new InvalidDataException("Additional data arrived after measurement ended.");
        if (FrameLength(frame) != frame.Length)
            throw new InvalidDataException("Invalid vibration packet length.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(frame[^4..]) != Crc32(frame[..^4]))
            throw new InvalidDataException("The vibration packet failed its CRC32 check. Check the USB connection.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(frame[4..]) != Count)
            throw new InvalidDataException("A vibration packet is missing or out of order.");
        int status = BinaryPrimitives.ReadUInt16LittleEndian(frame[10..]);
        if (status != 0)
            throw new InvalidDataException(status switch
            {
                1 => "The board canceled the measurement.",
                2 => "The board lost samples or its buffer overflowed.",
                3 => "The board rejected the command. Check the OVB1 firmware.",
                4 => "The USB transfer timed out.",
                _ => $"Unknown OVB1 status code ({status})."
            });

        if (frame.Length < MaxFrameSize)
        {
            if (Count != samples.Length) throw new InvalidDataException("The vibration recording ended early.");
            Finished = true;
            return [];
        }
        if (Count + BlockSize > samples.Length) throw new InvalidDataException("The board sent more samples than expected.");

        // Validate the entire block before advancing either the sequence or the signal filter.
        Span<ushort> adc = stackalloc ushort[BlockSize];
        for (int i = 0; i < BlockSize; i++)
        {
            adc[i] = BinaryPrimitives.ReadUInt16LittleEndian(frame[(HeaderSize + 2 * i)..]);
            if (adc[i] > 4095) throw new InvalidDataException("The vibration sensor reading is outside the 12-bit ADC range.");
        }

        // Initialize to the actual first level, suppressing gravity/bias without a startup impulse.
        // One-pole 18 Hz DC blocker with a fixed passband gain of 0.01 per ADC count.
        var mono = new float[BlockSize * Ratio];
        if (Count == 0) previous = adc[0];
        for (int i = 0; i < BlockSize; i++)
        {
            double next = Pole * filtered + .005 * (1 + Pole) * (adc[i] - previous);
            previous = adc[i];
            // Continue linear interpolation across packet boundaries. No automatic gain or tone source.
            for (int j = 0; j < Ratio; j++)
            {
                double v = filtered + (next - filtered) * (j + 1) / Ratio;
                mono[i * Ratio + j] = (float)Math.Clamp(v, -1, 1);
            }
            filtered = next;
        }
        adc.CopyTo(samples.AsSpan(Count));
        Count += BlockSize;
        return mono;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = uint.MaxValue;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xEDB88320u);
        }
        return ~crc;
    }
}
