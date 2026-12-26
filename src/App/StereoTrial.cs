namespace OrbitSoundCapture;

// Keep the two quiet references separate. The live Auto mix is useful for
// the meter and an early stop, but can hide a response on the quieter side.
internal sealed class StereoTrial(Action<float[]> preview) : IDisposable
{
    private const int Frames = 5 * Sound.Rate;
    private readonly float[] left = new float[Frames], right = new float[Frames];
    private readonly AutoPair live = new(preview);
    private int l, r;

    private static void Copy(float[] data, float[] destination, ref int position)
    {
        int count = Math.Min(data.Length, Frames - position);
        data.AsSpan(0, count).CopyTo(destination.AsSpan(position));
        position += count;
    }

    public void Left(float[] data)
    {
        Copy(data, left, ref l);
        live.Left(data);
    }

    public void Right(float[] data)
    {
        Copy(data, right, ref r);
        live.Right(data);
    }

    // Only called after the worker has joined. Data belongs to the trial
    // until Dispose, so the caller copies the winning side into the mono take.
    public (float[] Samples, int Channel, bool Passed, string Summary)? Finish()
    {
        live.Finish();
        if (l != Frames || r != Frames) return null;
        var result = LineSignal.CompareTrial(left, right);
        return (result.Channel == 0 ? left : right, result.Channel, result.Passed, result.Summary);
    }

    public void Dispose()
    {
        Array.Clear(left);
        Array.Clear(right);
    }
}
