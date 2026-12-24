using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace OrbitSoundCapture;

/// <summary>Export original 4 kHz ADC counts before filtering or interpolation.</summary>
public static class AdcCsv
{
    public static void Save(string path, ushort[] samples)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length == 0) throw new ArgumentException("No sensor data to save.", nameof(samples));

        string destination = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(destination) ?? throw new ArgumentException("Enter a file name.", nameof(path));
        string staging = Path.Combine(folder, "coilflip-" + Path.GetRandomFileName());
        bool created = false;
        try
        {
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using (var writer = new StreamWriter(output, new UTF8Encoding(false), 16_384, leaveOpen: true))
                {
                    writer.WriteLine("sample,seconds,adc_12bit");
                    for (int i = 0; i < samples.Length; i++)
                    {
                        ushort adc = samples[i];
                        if (adc > 4095) throw new InvalidDataException("The ADC reading is outside the 12-bit range.");
                        decimal seconds = (decimal)i / VibrationProtocol.SampleRate;
                        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{i},{seconds:F5},{adc}"));
                    }
                }
                output.Flush(flushToDisk: true);
            }
            File.Move(staging, destination, overwrite: true);
            created = false;
        }
        finally
        {
            if (created) File.Delete(staging);
        }
    }
}
