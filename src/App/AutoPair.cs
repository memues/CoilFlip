using System.IO;

namespace OrbitSoundCapture;

/// <summary>Routes one side at a time without adding opposite-polarity signals together.</summary>
internal sealed class AutoPair(Action<float[]> send)
{
    private const int Frame = Sound.Rate / 10;
    private readonly float[] left = new float[Frame], right = new float[Frame];
    private float[]? pending;
    private int count, selected = -1, lead;
    private double leftFloor = double.NaN, rightFloor = double.NaN;

    public void Left(float[] samples)
    {
        if (pending != null) throw new InvalidDataException("Unpaired left audio packet.");
        pending = samples;
    }

    public void Right(float[] samples)
    {
        if (pending == null || samples.Length != pending.Length)
            throw new InvalidDataException("Line In channel timing mismatch.");
        int offset = 0;
        while (offset < samples.Length)
        {
            int n = Math.Min(samples.Length - offset, Frame - count);
            pending.AsSpan(offset, n).CopyTo(left.AsSpan(count));
            samples.AsSpan(offset, n).CopyTo(right.AsSpan(count));
            offset += n;
            count += n;
            if (count == Frame) Emit();
        }
        pending = null;
    }

    public void Finish()
    {
        if (pending != null) throw new InvalidDataException("Incomplete Line In channel pair.");
        if (count > 0) Emit();
        Array.Clear(left);
        Array.Clear(right);
    }

    // Give a sustained rise over the quieter background extra weight. A
    // dominant mains tone or overloaded input should not win on volume alone.
    private static double Score(ReadOnlySpan<float> samples, ref double floor)
    {
        var m = LineSignal.Analyze(samples);
        if (m.Invalid || m.Level <= -120) return -300;
        if (m.Hum || m.Overload) return m.Level - 125;
        floor = double.IsNaN(floor) ? m.Level : Math.Min(m.Level, floor + 0.2);
        return m.Level + Math.Min(18, (m.Level - floor) * 0.6);
    }

    private void Emit()
    {
        int old = selected;
        if (count == Frame || selected < 0)
        {
            double a = Score(left.AsSpan(0, count), ref leftFloor);
            double b = Score(right.AsSpan(0, count), ref rightFloor);
            double advantage = selected == 0 ? b - a : a - b;
            if (selected < 0) selected = b > a ? 1 : 0;
            else if (advantage < 6) lead = 0;
            else if (advantage >= 24 || ++lead >= 2)
            {
                selected = 1 - selected;
                lead = 0;
            }
        }

        float[] current = selected == 0 ? left : right;
        var output = current.AsSpan(0, count).ToArray();
        if (old >= 0 && old != selected)
        {
            // Switch at the closest waveform crossing in the first 5 ms.
            // Never average channels, duplicate frames or alter the peak level.
            float[] previous = old == 0 ? left : right;
            int cut = 0;
            float best = float.PositiveInfinity;
            for (int i = 0; i < Math.Min(count, Sound.Rate / 200); i++)
            {
                float gap = Math.Abs(previous[i] - current[i]);
                if (gap < best) { best = gap; cut = i; }
            }
            previous.AsSpan(0, cut).CopyTo(output);
        }
        count = 0;
        send(output);
    }
}
