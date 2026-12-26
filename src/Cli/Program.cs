using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using NAudio.Wave;
using OrbitSoundCapture;

namespace AnalogSpeaker.Cli;

public static class Program
{
    private const string Product = "CoilFlip";
    private const string PersonalUse = "Use your own test audio. Do not record or stream anyone else.";
    private const string DesktopRetasking = "Use the desktop app to switch supported Realtek outputs to inputs.";
    private const string Usage = """
        coilflip-cli.exe list
        coilflip-cli.exe jacks [--green]
        coilflip-cli.exe jacks --rear-green
        coilflip-cli.exe jacks --speakers
        coilflip-cli.exe record --input ID|green --seconds N --out recording.wav [--channel auto|left|right|1..64] [--gain 0..60]
        coilflip-cli.exe record --input ID|green --unlimited --out recording.wav [--channel auto|left|right|1..64] [--gain 0..60]
        coilflip-cli.exe test --input ID|green [--channel auto|left|right|1..64]
        coilflip-cli.exe compare --input ID|green
        coilflip-cli.exe music --input ID|green --output ID [--channel auto|left|right|1..64]
        coilflip-cli.exe reduce --input ID|green --output ID --seconds N --out cleaned.wav [--channel auto|left|right|1..64] [--gain 0..60]
        coilflip-cli.exe reduce-files --line line-in.wav --reference reference.wav --out cleaned.wav
        coilflip-cli.exe stream --input ID --url-env NAME [--secret-env NAME] [--channel left|right|1..64] [--seconds N] [--gain 0..60]
        coilflip-cli.exe --version | --help

        Run 'list' for Windows analog input and playback IDs. Use an exact input ID
        for an external mic jack, auxiliary input or speaker/headphone feed.
        Mic jacks and speaker/headphone feeds require interactive YES for each use.
        A speaker feed may carry only PC playback. Realtek jack switching is desktop-only.
        Run 'jacks' to check analog jack colors, roles and plug detection without recording.
        'jacks --green' exits 0 for a verified green default or 3 if none is available.
        'jacks --rear-green' checks only rear green 3.5 mm rows. Exit 0 requires
        one connected Line In. Matching colors never prove simultaneous use.
        'jacks --speakers' lists playback outputs and separate built-in speaker feeds.
        Use --input green for a single verified green Line In. It never falls back
        to another input or changes jack settings. Streaming requires a verified Line In ID.
        Channels start at 1. Left is 1 and right is 2. Use any available channel up to 64.
        'record', 'test', 'music' and 'reduce' default to auto. This uses the sole mono channel
        or selects one signal from the first pair without mixing the two channels.
        'stream' uses a fixed channel and defaults to left. Gain defaults to 0 dB.
        WAV files are mono at 48 kHz.
        Existing files are never overwritten. Unlimited recordings split every six hours.
        'test' compares 2 seconds of silence with 3 seconds of humming.
        'compare' checks channels 1 and 2 together for 10 seconds. Follow the prompts.
        For a single speaker, repeat the same sound twice. No settings are changed.
        'music' plays a melody, stops recording and plays back the captured sound.
        Tests run in memory. Press Enter, Esc, Q or Ctrl+C to stop.
        'reduce' records the selected input for 2 to 60 seconds. All apps playing on the chosen
        output form an in-memory mono reference for playback echo reduction.
        Type YES in an interactive terminal to start. Only the processed WAV is saved.
        Some playback can remain. No file is saved on cancellation or failed reduction.
        'reduce-files' processes two local mono PCM16 WAV files offline. Each must be
        48 kHz and 2 to 60 seconds long. The files may differ in length.
        No audio devices are opened. Output uses the Line In duration and 0 dB gain.
        For 'stream', use --url-env to name the environment variable holding the full
        SRT, RTMPS or RTMP URL. Streaming requires FFmpeg on PATH.
        Use --secret-env for the SRT passphrase variable only. Keep URLs and
        passphrases out of the command. Send audio only to your own private receiver.
        Type YES in an interactive terminal to start streaming. Without --seconds,
        the stream runs until you stop it.
        Support CoilFlip · https://www.patreon.com/gargamelus
        """;

    private sealed class UsageError(string message) : Exception(message);
    private sealed class DeviceError(string message) : Exception(message);
    private sealed class StreamError(string message) : Exception(message);
    private sealed record Options(string Command, string Input, int Channel, string? Output,
        long Limit, string? Path, int Gain, string? UrlEnv = null, string? SecretEnv = null);

    public static int Main(string[] args)
    {
        try
        {
            var english = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentCulture = english;
            CultureInfo.CurrentUICulture = english;
            if (Console.IsOutputRedirected) Console.OutputEncoding = new UTF8Encoding(false);
            if (args is [] or ["help" or "--help" or "-h"] or ["record" or "music" or "test" or "compare" or "list" or "jacks" or "reduce" or "reduce-files" or "stream", "--help"])
            {
                Console.WriteLine(Product);
                Console.WriteLine(PersonalUse);
                Console.WriteLine(Usage);
                return 0;
            }
            if (args is ["--version"])
            {
                var assembly = typeof(Program).Assembly;
                string? version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                Console.WriteLine($"{Product} {version?.Split('+', 2)[0] ?? assembly.GetName().Version?.ToString(3)}");
                return 0;
            }
            if (args is ["list"])
            {
                Show("Analog recording inputs", LineInput.AnalogDevices());
                Show("Audio outputs", WasapiEngine.Devices());
                Console.WriteLine(DesktopRetasking);
                return 0;
            }
            if (args is ["jacks", "--speakers"])
            {
                var report = JackInspector.Scan();
                Console.WriteLine("Speaker outputs · metadata only · no audio recorded");
                foreach (var speaker in report.Speakers)
                {
                    string id = string.IsNullOrWhiteSpace(speaker.OutputId) ? "------------" : Id(speaker.OutputId);
                    Console.WriteLine($"  {id}  {speaker.Name} · {speaker.Connection} · {speaker.State} · Playback only");
                }
                Console.WriteLine(report.SpeakerSummary);
                foreach (var row in report.Ports.Where(p => p.SpeakerFeed && p.CanUse && p.InputId != null))
                    Console.WriteLine($"  {Id(row.InputId!)}  {row.DeviceName} · {row.Location} · {row.Role} · Local input · YES required");
                Console.WriteLine(DesktopRetasking);
                return 0;
            }
            if (args is ["jacks"] or ["jacks", "--green" or "--rear-green"])
            {
                var report = JackInspector.Scan();
                bool rear = args is ["jacks", "--rear-green"];
                Console.WriteLine("Analog jack check · no audio recorded");
                if (args.Length == 1) Console.WriteLine(report.SpeakerSummary);
                foreach (var row in report.Ports)
                {
                    if (rear && !row.RearGreen) continue;
                    string id = row.CanUse && row.InputId != null ? Id(row.InputId) : "------------";
                    Console.WriteLine($"  {id}  {row.ColorName} · {row.Location} · {row.Role} · {row.Status} · {row.DeviceName}");
                }
                if (rear)
                {
                    Console.WriteLine(report.RearSummary);
                    return report.Ports.Count(p => p.RearGreen && p.ConfirmedGreen) == 1 ? 0 : 3;
                }
                Console.WriteLine(report.Summary);
                if (args.Length == 1) Console.WriteLine(DesktopRetasking);
                var preferred = PreferredGreen(report);
                if (preferred != null)
                    Console.WriteLine($"Preferred green Line In · {Id(preferred)} · --input green");
                if (!report.Ports.Any(p => p.CanUse)) Console.WriteLine("No individually selectable analog input found.");
                if (args.Length == 2)
                {
                    if (preferred == null) return Error(3, "No unique, verified green Line In is connected.");
                    var format = LineInput.Describe(preferred);
                    if (format.Channels is < 1 or > LineInput.MaxChannels)
                        return Error(3, "The green Line In channel count is unsupported.");
                    Console.WriteLine($"Verified input format · {format.Description} · Signal quality untested");
                }
                return 0;
            }
            if (args is ["reduce-files", ..])
            {
                Console.Error.WriteLine(PersonalUse);
                return ReduceFiles(args);
            }
            var options = Parse(args);
            Console.Error.WriteLine(PersonalUse);
            using var cast = options.Command == "stream" ? CreateCast(options) : null;
            if (cast != null) RequireTerminal(Confirmation.Stream);
            if (options.Command == "reduce") RequireTerminal(Confirmation.Reduce);
            var input = options.Input == "green"
                ? PreferredGreen(JackInspector.Scan()) ?? throw new DeviceError(
                    "No unique, verified green Line In is available. Run 'coilflip-cli.exe jacks' to check the ports.")
                : cast != null ? Find(LineInput.Devices(), options.Input, "Line In device")
                : Find(LineInput.AnalogDevices(), options.Input, "analog input");
            if (NeedsConfirmation(input)) RequireTerminal(Confirmation.Capture);
            var output = options.Output == null ? null : Find(WasapiEngine.Devices(), options.Output, "audio output");
            int channels = LineInput.Describe(input).Channels;
            if (channels is < 1 or > LineInput.MaxChannels)
                throw new DeviceError("The input must have between 1 and 64 channels.");
            if (options.Command == "compare" && channels < 2)
                throw new DeviceError("Comparison requires two input channels. Use 'test' for a mono source.");
            if (options.Channel >= channels)
                throw new DeviceError(channels == 1
                    ? "This input is mono. Use --channel left or --channel 1."
                    : $"Channel {options.Channel + 1} is unavailable. Select a channel from 1 to {channels}.");
            return Run(options, input, output, cast, channels);
        }
        catch (UsageError e) { return Error(2, e.Message + " Run 'coilflip-cli.exe --help' for help."); }
        catch (DeviceError e) { return Error(3, e.Message); }
        catch (StreamError e) { return Error(7, e.Message); }
        // A networking library's error may include the full destination or a credential.
        catch (Exception) when (args is ["stream", ..])
        { return Error(7, "The stream stopped. Check the input, destination and network connection."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { return Error(4, e.Message); }
        catch (Exception e) { return Error(5, e.Message); }
    }

    private static int Error(int code, string message)
    {
        Console.Error.WriteLine("Error · " + message);
        return code;
    }

    private static bool NeedsConfirmation(Endpoint input) =>
        input.Analog is { IsMicrophone: true } or { IsTransducer: true };

    private static string Id(Endpoint endpoint) => Id(endpoint.SelectionId);

    private static string Id(string selectionId) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(selectionId)).AsSpan(0, 6));

    private static void Show(string title, IReadOnlyList<Endpoint> devices)
    {
        Console.WriteLine(title);
        if (devices.Count == 0) Console.WriteLine("  No compatible devices found.");
        foreach (var d in devices)
        {
            string note = NeedsConfirmation(d) ? " · Local only · YES required" : d.LocalOnly ? " · Local only" : "";
            Console.WriteLine($"  {Id(d)}  {d.Label}{note}");
        }
    }

    private static Endpoint? PreferredGreen(JackReport report)
    {
        return report.PreferredGreenId == null ? null : report.PreferredGreen(LineInput.Devices());
    }

    private static Endpoint Find(IReadOnlyList<Endpoint> devices, string id, string role)
    {
        var found = devices.Where(d => Id(d).Equals(id, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (found.Length != 1 || string.IsNullOrWhiteSpace(found[0].Id))
            throw new DeviceError($"Could not identify a unique {role} for this ID. Run 'coilflip-cli.exe list' to check the IDs.");
        return found[0];
    }

    private static Options Parse(string[] args)
    {
        string command = args[0];
        if (command is not ("record" or "music" or "test" or "compare" or "reduce" or "stream"))
            throw new UsageError("Unknown command or option.");
        if (args.Any(a => a.Contains("://", StringComparison.Ordinal)))
            throw new UsageError("Keep the streaming URL out of the command. Use --url-env with the environment variable name.");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i++)
        {
            string key = args[i];
            bool allowed = key switch
            {
                "--input" => true,
                "--channel" => command != "compare",
                "--seconds" or "--gain" => command is "record" or "reduce" or "stream",
                "--unlimited" => command == "record",
                "--out" => command is "record" or "reduce",
                "--url-env" or "--secret-env" => command == "stream",
                "--output" => command is "music" or "reduce",
                _ => false
            };
            if (!allowed) throw new UsageError("Invalid option for this command.");
            if (values.ContainsKey(key)) throw new UsageError($"Use {key} only once.");
            if (key == "--unlimited") { values.Add(key, "true"); continue; }
            if (++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(args[i])) throw new UsageError($"{key} requires a value.");
            values.Add(key, args[i]);
        }

        string DeviceId(string key)
        {
            if (!values.TryGetValue(key, out var id) || id.Length != 12 || !id.All(char.IsAsciiHexDigit))
                throw new UsageError($"{key} requires a 12-digit hexadecimal device ID from 'list'.");
            return id;
        }
        int Integer(string key, int min, int max)
        {
            if (!values.TryGetValue(key, out var raw) || !int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ||
                n < min || n > max) throw new UsageError($"{key} requires an integer from {min} to {max}.");
            return n;
        }
        string VariableName(string key)
        {
            if (!values.TryGetValue(key, out var name) ||
                !(char.IsAsciiLetter(name[0]) || name[0] == '_') ||
                !name.All(c => c == '_' || char.IsAsciiLetterOrDigit(c)))
                throw new UsageError($"{key} requires a valid environment variable name.");
            return name;
        }

        string input = values.GetValueOrDefault("--input") == "green" && command != "stream"
            ? "green" : DeviceId("--input");
        if (command == "compare") return new(command, input, 0, null, 10 * Sound.Rate, null, 0);
        int channel = values.GetValueOrDefault("--channel", command == "stream" ? "left" : "auto") switch
        {
            "auto" when command == "stream" => throw new UsageError("Streaming requires a fixed channel. Use left, right or a number from 1 to 64."),
            "auto" => LineInput.AutoChannel,
            "left" => 0, "right" => 1,
            string number when number.Length is 1 or 2 && number[0] != '0' && number.All(char.IsAsciiDigit)
                => Integer("--channel", 1, LineInput.MaxChannels) - 1,
            _ => throw new UsageError(command == "stream"
                ? "Use --channel left, right or a number from 1 to 64."
                : "Use --channel auto, left, right or a number from 1 to 64.")
        };
        if (command is "test" or "music")
            return new(command, input, channel, command == "music" ? DeviceId("--output") : null,
                (command == "music" ? 11 : 5) * Sound.Rate, null, 0);
        if (command == "record" && values.ContainsKey("--seconds") == values.ContainsKey("--unlimited"))
            throw new UsageError("Choose exactly one duration option, --seconds N or --unlimited.");
        long limit = command == "reduce" ? Integer("--seconds", 2, 60) * Sound.Rate :
            !values.ContainsKey("--seconds") ? long.MaxValue :
            (long)Integer("--seconds", 1, int.MaxValue) * Sound.Rate;
        int gain = values.ContainsKey("--gain") ? Integer("--gain", 0, 60) : 0;
        if (command == "stream")
            return new(command, input, channel, null, limit, null, gain, VariableName("--url-env"),
                values.ContainsKey("--secret-env") ? VariableName("--secret-env") : null);
        if (!values.TryGetValue("--out", out string? path) ||
            !string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)))
            throw new UsageError("--out requires a file name ending in .wav.");
        return new(command, input, channel, command == "reduce" ? DeviceId("--output") : null,
            limit, Path.GetFullPath(path), gain);
    }

    private static AudioCast CreateCast(Options options)
    {
        string? url = Environment.GetEnvironmentVariable(options.UrlEnv!);
        if (string.IsNullOrWhiteSpace(url) || url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\') ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host) ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Port == 0 ||
            uri.Scheme is not ("srt" or "rtmps" or "rtmp") ||
            (uri.Scheme == "srt" ? uri.Port < 1 : uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length < 2))
            throw new UsageError("Set the URL variable to srt://host:port or a full RTMP or RTMPS URL.");
        string? secret = null;
        if (options.SecretEnv != null)
        {
            if (uri.Scheme != "srt") throw new UsageError("--secret-env is only available for SRT.");
            secret = Environment.GetEnvironmentVariable(options.SecretEnv);
            if (string.IsNullOrWhiteSpace(secret)) throw new UsageError("The SRT passphrase variable is missing or empty.");
        }
        try { return new AudioCast(url, secret, options.Gain); }
        catch (Exception) { throw new UsageError("Invalid streaming URL or SRT passphrase."); }
    }

    private enum Confirmation { Stream, Reduce, Capture }

    private static void RequireTerminal(Confirmation purpose)
    {
        // Windows Terminal can use a pseudoconsole with no visible console HWND.
        if (Environment.UserInteractive && !Console.IsInputRedirected && !Console.IsOutputRedirected) return;
        const string reason = " requires an interactive terminal with no input or output redirection.";
        if (purpose == Confirmation.Stream) throw new StreamError("Streaming" + reason);
        throw new UsageError((purpose == Confirmation.Reduce ? "Playback reduction" : "This input") + reason);
    }

    private static bool Confirm(AudioCast cast, Options options, StopKeys keys)
    {
        // Display only the host and port from the sanitized destination.
        if (!Uri.TryCreate(cast.Target, UriKind.Absolute, out var target) || target.Port < 1 ||
            string.IsNullOrWhiteSpace(target.Host)) throw new StreamError("Could not verify the streaming destination.");
        string duration = options.Limit == long.MaxValue ? "until you stop" : $"{options.Limit / Sound.Rate} s";
        Console.WriteLine($"Destination · {target.Host}:{target.Port} · {ChannelLabel(options.Channel)} · {options.Gain} dB · {duration}");
        if (target.Scheme == "rtmp" || (target.Scheme == "srt" && options.SecretEnv == null))
            Console.WriteLine("Warning · This stream will be unencrypted.");
        Console.WriteLine("Anyone who can inspect FFmpeg's command line may see your stream key or passphrase.");
        return ConfirmYes(keys, "To send Line In audio to this destination", Confirmation.Stream);
    }

    private static bool ConfirmYes(StopKeys keys, string action, Confirmation purpose)
    {
        RequireTerminal(purpose);
        if (Console.KeyAvailable) return false; // Do not accept a queued answer.
        const string answer = "YES";
        Console.Write($"{action}, type {answer} and press Enter. ");
        int typed = 0;
        while (!keys.Cancelled)
        {
            if (!Console.KeyAvailable) { Thread.Sleep(20); continue; }
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                RequireTerminal(purpose);
                return typed == answer.Length && !keys.Cancelled;
            }
            if (key.Key == ConsoleKey.Backspace && typed > 0)
            {
                typed--;
                Console.Write("\b \b");
                continue;
            }
            if (typed >= answer.Length || key.KeyChar != answer[typed]) return false;
            Console.Write(answer[typed++]);
        }
        return false;
    }

    private static string FileCountText(int count) => count == 1 ? "1 file" : $"{count} files";

    private static string ChannelLabel(int channel) => channel is 0 or 1
        ? $"{LineInput.ChannelName(channel)} ({channel + 1})" : LineInput.ChannelName(channel);

    private static int Compare(Endpoint input, StopKeys keys, int limit)
    {
        using var line = new LineInput();
        var left = new float[limit];
        var right = new float[limit];
        int leftCount = 0, rightCount = 0;
        Exception? failure = null;
        line.Failed += error => Interlocked.CompareExchange(ref failure, error, null);

        // Each channel has one writer. Publish its count only after copying the samples.
        static void Copy(float[] samples, float[] target, ref int position)
        {
            int offset = position;
            int count = Math.Min(samples.Length, target.Length - offset);
            samples.AsSpan(0, count).CopyTo(target.AsSpan(offset));
            Volatile.Write(ref position, offset + count);
            Array.Clear(samples);
        }

        try
        {
            Console.WriteLine("10-second comparison · No files saved. No channel settings changed.");
            Console.WriteLine("Use each earpiece in turn. For one speaker, say 'ah' near it at both prompts.");
            Console.WriteLine("1 / 4 · Stay quiet for 2 seconds. Keep the speakers still.");
            if (keys.Poll()) return keys.ExitCode;
            try
            {
                line.StartPair(input, data => Copy(data, left, ref leftCount),
                    data => Copy(data, right, ref rightCount));
                var progress = Stopwatch.StartNew();
                int previous = 0, step = 0;
                while (!keys.Poll())
                {
                    if (Volatile.Read(ref failure) is Exception error) throw error;
                    int frames = Math.Min(Volatile.Read(ref leftCount), Volatile.Read(ref rightCount));
                    if (frames >= limit) break;
                    if (frames != previous) { progress.Restart(); previous = frames; }
                    if (progress.ElapsedMilliseconds > 4000)
                        throw new TimeoutException("The selected input stopped sending data.");
                    int next = (frames / Sound.Rate) switch { >= 7 => 3, >= 5 => 2, >= 2 => 1, _ => 0 };
                    if (step != next)
                    {
                        step = next;
                        Console.WriteLine(step switch
                        {
                            1 => "2 / 4 · Say 'ah' near the left speaker for 3 seconds. Avoid touching it.",
                            2 => "3 / 4 · Stay quiet for 2 seconds. Move to the right side if needed.",
                            _ => "4 / 4 · Say 'ah' near the right speaker for 3 seconds."
                        });
                    }
                    Thread.Sleep(15);
                }
            }
            finally { line.Stop(); }

            if (keys.Cancelled) return keys.ExitCode;
            if (Volatile.Read(ref failure) is Exception finalError) throw finalError;
            if (line.Interruptions > 0 || leftCount != limit || rightCount != limit)
                return Error(5, "An interruption made the comparison inconclusive. Repeat the test.");
            var result = LineSignal.Recommend(left, right);
            Console.WriteLine(result.Guidance);
            if (result.Channel is int choice)
                Console.WriteLine($"Suggested option · --channel {(choice == 0 ? "left" : "right")}");
            return 0;
        }
        finally
        {
            Array.Clear(left);
            Array.Clear(right);
        }
    }

    private static string LocalWavPath(string value, bool destination)
    {
        const string message = "Use local .wav paths without network drives, links or device paths.";
        if (value.Replace('/', '\\').StartsWith(@"\\", StringComparison.Ordinal) ||
            value.Contains("://", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(value), ".wav", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(value)))
            throw new UsageError(message);
        string path = Path.GetFullPath(value);
        string root = Path.GetPathRoot(path)!;
        if (root.Length != 3 || !char.IsAsciiLetter(root[0]) || path.AsSpan(3).Contains(':') ||
            new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram or DriveType.CDRom))
            throw new UsageError(message);

        // Check parents before touching a child that could be redirected to a network share.
        string current = root;
        foreach (string component in path[root.Length..].Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, component);
            if (destination && current == path) break;
            if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new UsageError(message);
        }
        return path;
    }

    private static int PcmFrames(WaveFileReader reader, FileStream source)
    {
        var format = reader.WaveFormat;
        if (format.Encoding != WaveFormatEncoding.Pcm || format.Channels != 1 ||
            format.SampleRate != Sound.Rate || format.BitsPerSample != 16 ||
            format.BlockAlign != 2 || format.AverageBytesPerSecond != Sound.Rate * 2)
            throw new UsageError("Both WAV files must be uncompressed 16-bit mono PCM at 48 kHz.");
        if (reader.Length % 2 != 0 || reader.Length > source.Length - source.Position ||
            reader.Length is < 4 * Sound.Rate or > 120 * Sound.Rate)
            throw new UsageError("Each WAV must contain 2 to 60 seconds of complete audio frames.");
        return checked((int)(reader.Length / 2));
    }

    private static void ReadPcm(WaveFileReader reader, float[] samples)
    {
        var bytes = new byte[8192];
        try
        {
            for (int first = 0; first < samples.Length; first += bytes.Length / 2)
            {
                int count = Math.Min(bytes.Length / 2, samples.Length - first);
                reader.ReadExactly(bytes, 0, count * 2);
                for (int i = 0; i < count; i++)
                    samples[first + i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(2 * i)) / 32768f;
            }
        }
        finally { Array.Clear(bytes); }
    }

    private static int ReduceFiles(string[] args)
    {
        const string syntax = "Use reduce-files --line line-in.wav --reference reference.wav --out cleaned.wav.";
        if (args.Length != 7) throw new UsageError(syntax);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i += 2)
        {
            if (args[i] is not ("--line" or "--reference" or "--out") ||
                args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
                !values.TryAdd(args[i], args[i + 1])) throw new UsageError(syntax);
        }
        string path = LocalWavPath(values["--out"], destination: true);
        ValidateDestination(path);
        string line = LocalWavPath(values["--line"], destination: false);
        string reference = LocalWavPath(values["--reference"], destination: false);
        using var lineFile = File.OpenRead(line);
        using var referenceFile = File.OpenRead(reference);
        if (lineFile.Length > 8 * 1024 * 1024 || referenceFile.Length > 8 * 1024 * 1024)
            throw new UsageError("Each WAV file must be at most 8 MiB including metadata.");
        using var lineReader = new WaveFileReader(lineFile);
        using var referenceReader = new WaveFileReader(referenceFile);
        // Validate both streams before allocating either sample array.
        int lineFrames = PcmFrames(lineReader, lineFile);
        int referenceFrames = PcmFrames(referenceReader, referenceFile);
        var input = new float[lineFrames];
        var playback = new float[referenceFrames];
        try
        {
            ReadPcm(lineReader, input);
            ReadPcm(referenceReader, playback);
            var result = PlaybackReduction.Reduce(input, playback);
            try { return SaveReduction(result, path, 0); }
            finally { Array.Clear(result.Samples); }
        }
        finally
        {
            Array.Clear(input);
            Array.Clear(playback);
        }
    }

    private static void ValidateDestination(string path)
    {
        if (Path.Exists(path)) throw new IOException("The destination already exists. Choose a new WAV file.");
        if (!Directory.Exists(Path.GetDirectoryName(path))) throw new DirectoryNotFoundException("The output folder does not exist.");
    }

    private static int CanceledReduction(StopKeys keys)
    {
        Console.WriteLine("\nPlayback reduction canceled. No WAV saved.");
        return keys.Cancelled ? keys.ExitCode : 6;
    }

    private static int SaveReduction(ReductionResult result, string path, int gain, StopKeys? keys = null)
    {
        if (!result.Applied || result.Samples.Length == 0)
            return Error(5, $"Playback reduction was not applied. No WAV saved. {result.Summary}");

        // Only stage processed audio. The final move also rejects a destination
        // created by another process while the capture was in progress.
        string staging = Path.Combine(Path.GetDirectoryName(path)!, "coilflip-" + Path.GetRandomFileName());
        var writer = new ContinuousWav(staging, gain);
        bool staged = true;
        try
        {
            using (writer) writer.Append(result.Samples);
            if (keys != null && keys.Poll()) return CanceledReduction(keys);
            File.Move(staging, path, overwrite: false);
            staged = false;
        }
        finally { if (staged) File.Delete(staging); }
        Console.WriteLine(result.Summary);
        Console.WriteLine($"Saved processed WAV · {path}");
        return 0;
    }

    private static int Reduce(Options options, Endpoint input, Endpoint output, StopKeys keys)
    {
        int seconds = checked((int)(options.Limit / Sound.Rate));
        string path = options.Path!;
        ValidateDestination(path);
        Console.WriteLine($"Playback reduction · {seconds} s · {options.Gain} dB · {path}");
        Console.WriteLine("The selected input may pick up room sounds. All apps playing on the selected output will");
        Console.WriteLine("be captured at the same time as an in-memory mono reference. Play only your own test audio.");
        Console.WriteLine("Only the processed WAV will be saved. It may still contain playback. No audio will be streamed.");
        if (!ConfirmYes(keys, "To capture both sources", Confirmation.Reduce) || keys.Poll()) return CanceledReduction(keys);

        using var cancellation = new CancellationTokenSource();
        int elapsed = 0, shown = 0;
        var progress = new Progress<double>(fraction => Volatile.Write(ref elapsed, (int)(fraction * seconds)));
        Console.WriteLine("Recording input and playback reference. Press Enter, Esc, Q or Ctrl+C to cancel.");
        var operation = DuplexCapture.RunAsync(input, output, options.Channel, seconds, progress, cancellation.Token);
        try
        {
            while (!operation.IsCompleted)
            {
                if (keys.Poll()) { cancellation.Cancel(); break; }
                int current = Volatile.Read(ref elapsed);
                if (current > shown)
                {
                    shown = current;
                    Console.WriteLine(current >= seconds ? "Reducing playback echo..." : $"Recording · {current}/{seconds} s");
                }
                Thread.Sleep(25);
            }
            var result = operation.GetAwaiter().GetResult();
            if (keys.Poll()) return CanceledReduction(keys);
            return SaveReduction(result, path, options.Gain, keys);
        }
        catch (OperationCanceledException) when (keys.Cancelled) { return CanceledReduction(keys); }
        finally
        {
            // Even a lost console must stop both sources before returning.
            if (!operation.IsCompleted)
            {
                cancellation.Cancel();
                try { operation.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { }
            }
            if (operation.IsCompletedSuccessfully) Array.Clear(operation.Result.Samples);
        }
    }

    private static int Run(Options options, Endpoint input, Endpoint? output, AudioCast? cast, int channels)
    {
        using var keys = new StopKeys();
        var channel = options.Command == "compare" ? "Left (1) and Right (2)" :
            channels == 1 ? "Mono (1)" : ChannelLabel(options.Channel);
        Console.WriteLine($"Input · {Id(input)} · {input.Label} · {channel}");
        if (output != null) Console.WriteLine($"Output · {Id(output)} · {output.Label}");
        Console.WriteLine("Press Enter, Esc, Q or Ctrl+C to stop.");
        if (input.Analog is { IsMicrophone: true })
            Console.WriteLine("The selected mic jack can capture nearby conversations. Use a private space.");
        if (input.Analog is { IsTransducer: true })
            Console.WriteLine("This feed may carry only PC playback. Test with playback stopped and a nearby sound.");
        // Reduction has its own fresh confirmation covering both selected devices.
        if (options.Command == "reduce") return Reduce(options, input, output!, keys);
        if (NeedsConfirmation(input))
        {
            string duration = options.Limit == long.MaxValue ? "until you stop" : $"{options.Limit / Sound.Rate} s";
            Console.WriteLine($"Local {options.Command} · {duration} · {options.Path ?? "No file saved"}");
            if (!ConfirmYes(keys, "To capture from this input", Confirmation.Capture) || keys.Poll())
            {
                Console.WriteLine("\nCapture canceled. No recording started.");
                return keys.Cancelled ? keys.ExitCode : 6;
            }
        }
        if (options.Command == "compare") return Compare(input, keys, (int)options.Limit);

        using var writer = options.Path == null ? null : new ContinuousWav(options.Path, options.Gain);
        using var player = output == null ? null : new WasapiEngine();
        using var line = new LineInput();
        var clip = writer == null && cast == null ? new float[(int)options.Limit] : null;
        long frames = 0;
        Exception? failure = null;
        void Failed(Exception error) => Interlocked.CompareExchange(ref failure, error, null);
        void Receive(float[] block)
        {
            if (Volatile.Read(ref failure) != null || keys.Cancelled) return;
            long first = Interlocked.Read(ref frames);
            int count = (int)Math.Min(options.Limit - first, block.Length);
            if (count == 0) return;
            try
            {
                if (cast != null) cast.Append(count == block.Length ? block : block[..count]);
                else if (writer != null) writer.Append(count == block.Length ? block : block[..count]);
                else block.AsSpan(0, count).CopyTo(clip!.AsSpan((int)first));
                Interlocked.Add(ref frames, count);
            }
            catch (Exception ex) { Failed(ex); }
        }

        if (cast != null)
        {
            if (!Confirm(cast, options, keys))
            {
                Console.WriteLine("\nStream canceled. No audio was sent.");
                return keys.Cancelled ? keys.ExitCode : 6;
            }
            if (keys.Cancelled) return keys.ExitCode;
            try { cast.Start(); }
            catch (FileNotFoundException)
            { throw new StreamError("FFmpeg was not found. Check that it is installed and on PATH."); }
            if (keys.Poll()) return keys.ExitCode;
            if (cast.Failure != null)
                throw new StreamError("Could not start streaming. Check the destination and connection settings.");
            Console.WriteLine("CONNECTING · Opening Line In. Press Enter, Esc, Q or Ctrl+C to stop.");
        }
        else if (writer != null)
            Console.WriteLine($"Recording · {options.Gain} dB · {writer.CurrentPath}");
        else if (player != null) Console.WriteLine("An 8-second melody will play after 1 second of silence.");
        else Console.WriteLine("Stay quiet for 2 seconds. When prompted, hum for 3 seconds.");
        line.Failed += Failed;
        var clock = Stopwatch.StartNew();
        long lastProgress = 0, previous = 0, nextStatus = Sound.Rate;
        bool prompted = false;
        try
        {
            line.Start(input, Receive, options.Channel);
            while (!keys.Poll())
            {
                if (Volatile.Read(ref failure) is Exception error) throw error;
                if (player?.PlaybackError is Exception audioError) throw audioError;
                if (cast?.Failure != null)
                    throw new StreamError("The stream stopped. Check the destination and network connection.");
                long n = Interlocked.Read(ref frames);
                if (n >= options.Limit) break;
                if (n != previous) { lastProgress = clock.ElapsedMilliseconds; previous = n; }
                if (clock.ElapsedMilliseconds - lastProgress > 4000)
                    throw new TimeoutException("The selected input stopped sending data.");
                if ((writer != null || cast != null) && n >= nextStatus)
                {
                    Console.WriteLine(cast != null ? $"{(cast.Sending ? "STREAMING" : "CONNECTING")} · {n / Sound.Rate} s" :
                        $"Recording · {n / Sound.Rate} s · {FileCountText(writer!.FileCount)}");
                    nextStatus = n + (n < 10 * Sound.Rate ? Sound.Rate : 10 * Sound.Rate);
                }
                else if (!prompted && player != null && n >= Sound.Rate)
                {
                    prompted = true;
                    Console.WriteLine("Playing the melody · Recording from the selected input.");
                    player.Play(Sound.Example(), output!.Id, 0.35f);
                }
                else if (!prompted && options.Command == "test" && n >= 2 * Sound.Rate)
                {
                    prompted = true;
                    Console.WriteLine("Now hum for 3 seconds near the selected microphone, speaker or headphones.");
                }
                Thread.Sleep(15);
            }
        }
        finally
        {
            line.Stop();
            player?.Stop();
        }
        if (Volatile.Read(ref failure) is Exception finalError) throw finalError;
        if (line.Interruptions > 0) Console.Error.WriteLine($"Input interruptions · {line.Interruptions}");
        if (cast != null)
        {
            if (cast.Failure != null) throw new StreamError("Lost connection to the streaming destination.");
            string status = cast.Sending ? "Stream stopped" : "Stopped. Could not confirm transmission";
            Console.WriteLine($"{status} · {Interlocked.Read(ref frames) / (double)Sound.Rate:F2} s of Line In audio");
            return keys.ExitCode;
        }
        if (writer != null)
        {
            Console.WriteLine($"Recording stopped · {writer.Frames / (double)Sound.Rate:F2} s · {FileCountText(writer.FileCount)} · {writer.CurrentPath}");
            return keys.ExitCode;
        }
        if (keys.Cancelled) return keys.ExitCode;
        if (line.Interruptions > 0) return Error(5, "An interruption made the result inconclusive. Repeat the test.");
        if (player == null)
        {
            Console.WriteLine(LineSignal.Report(clip!));
            return 0;
        }

        var result = MelodyCheck.Analyze(clip!);
        Console.WriteLine(result.Matches == 0 ? "0/16 · No clear note matches." :
            $"{result.Matches}/16 notes matched · Level change {result.RiseDb:+0.0;-0.0;0} dB" +
            (result.Matches < 12 ? " · Weak match" : $" · Melody starts at {result.DelaySeconds:F2} s"));
        Console.WriteLine("Input closed. Now playing the recording alone.");
        var heard = LineSignal.Boost(clip!, 60);
        Array.Clear(clip!);
        clock.Restart();
        while (clock.ElapsedMilliseconds < 1100 && !keys.Poll()) Thread.Sleep(15);
        if (keys.Cancelled) return keys.ExitCode;
        player.Play(heard, output!.Id, 0.25f);
        clock.Restart();
        while (!keys.Poll() && player.Playing)
        {
            if (clock.ElapsedMilliseconds > 15000) throw new TimeoutException("The audio output did not respond.");
            Thread.Sleep(20);
        }
        if (!keys.Cancelled && player.PlaybackError != null) throw player.PlaybackError;
        if (!keys.Cancelled && clock.ElapsedMilliseconds < 10000) throw new IOException("Playback ended early.");
        player.Stop();
        Array.Clear(heard);
        return keys.ExitCode;
    }

    // Keep control handlers off the audio and file threads. Shutdown and WAV
    // finalization run on the main thread, even for Ctrl+Break or console close.
    private sealed class StopKeys : IDisposable
    {
        private delegate bool ControlHandler(uint type);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleCtrlHandler(ControlHandler handler, bool add);
        private readonly ControlHandler handler;
        private readonly ManualResetEventSlim finished = new();
        private int state;
        public bool Cancelled => Volatile.Read(ref state) != 0;
        public int ExitCode => Volatile.Read(ref state) == 2 ? 130 : 0;

        public StopKeys()
        {
            if (Console.IsInputRedirected && Console.IsOutputRedirected && Console.IsErrorRedirected)
                throw new InvalidOperationException("Use an interactive terminal to record.");
            handler = OnClose;
            Console.CancelKeyPress += OnCancel;
            if (!SetConsoleCtrlHandler(handler, true))
            {
                Console.CancelKeyPress -= OnCancel;
                throw new InvalidOperationException("Could not set up the terminal shutdown handler.");
            }
        }

        private void OnCancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            Interlocked.Exchange(ref state, 2);
        }

        private bool OnClose(uint type)
        {
            if (type is not (2 or 5 or 6)) return false;
            Interlocked.Exchange(ref state, 2);
            finished.Wait(3000);
            return false;
        }

        public bool Poll()
        {
            if (!Cancelled && !Console.IsInputRedirected && Console.KeyAvailable &&
                Console.ReadKey(true).Key is ConsoleKey.Enter or ConsoleKey.Escape or ConsoleKey.Q)
                Interlocked.CompareExchange(ref state, 1, 0);
            return Cancelled;
        }

        public void Dispose()
        {
            finished.Set();
            SetConsoleCtrlHandler(handler, false);
            Console.CancelKeyPress -= OnCancel;
        }
    }
}
