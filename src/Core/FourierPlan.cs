namespace OrbitSoundCapture;

/// <summary>Reusable radix-2 FFT. Both directions are unscaled.</summary>
internal sealed class FourierPlan
{
    private readonly double[] cos, sin;
    private readonly int[] reverse;

    public FourierPlan(int size)
    {
        if (size < 2 || !int.IsPow2(size)) throw new ArgumentOutOfRangeException(nameof(size));
        reverse = new int[size];
        cos = new double[size / 2];
        sin = new double[size / 2];
        for (int i = 0; i < size; i++)
        {
            reverse[i] = (reverse[i / 2] >> 1) | ((i & 1) * (size / 2));
            if (i < size / 2) (sin[i], cos[i]) = Math.SinCos(Math.Tau * i / size);
        }
    }

    public void Transform(double[] real, double[] imag, bool inverse, CancellationToken token = default)
    {
        int size = reverse.Length;
        if (real.Length != size || imag.Length != size) throw new ArgumentException("Incorrect FFT buffer length.");
        for (int i = 0; i < size; i++)
        {
            int j = reverse[i];
            if (j <= i) continue;
            (real[i], real[j]) = (real[j], real[i]);
            (imag[i], imag[j]) = (imag[j], imag[i]);
        }
        for (int width = 2; width <= size; width *= 2)
        {
            token.ThrowIfCancellationRequested();
            int half = width / 2, stride = size / width;
            for (int block = 0; block < size; block += width)
            {
                for (int j = 0; j < half; j++)
                {
                    int a = block + j, b = a + half, root = j * stride;
                    double c = cos[root], s = inverse ? sin[root] : -sin[root];
                    double x = c * real[b] - s * imag[b], y = s * real[b] + c * imag[b];
                    real[b] = real[a] - x;
                    imag[b] = imag[a] - y;
                    real[a] += x;
                    imag[a] += y;
                }
            }
        }
    }
}
