using System.Globalization;
using System.IO;
using System.Text;
using OrbitSoundCapture;
using NAudio.CoreAudioApi;

// Standalone, deterministic simulation. No live device discovery, streams or driver writes.
internal static class AudioSimulation
{
    internal static int Run(string? csv)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        using var file = csv == null ? null : new StreamWriter(new FileStream(csv, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false));
        file?.WriteLine("Suite,Family,Scenario,Expected,Actual,Result");
        int total = 0, failed = 0;
        static string Escape(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        void Suite(string title, Action<Action<string, string, string, string, bool>> simulate)
        {
            int start = total, errors = failed;
            void Check(string family, string scenario, string expected, string actual, bool pass)
            {
                total++;
                file?.WriteLine(string.Join(",", Escape(title), Escape(family), Escape(scenario),
                    Escape(expected), Escape(actual), pass ? "PASS" : "FAIL"));
                if (pass) return;
                if (failed++ - errors < 10)
                    Console.Error.WriteLine($"FAIL  {title} · {family} · {scenario} · expected {expected}, got {actual}");
            }
            simulate(Check);
            if (total == start) throw new InvalidOperationException($"No cases for {title}");
            Console.WriteLine($"{title}: {total - start} checks, {failed - errors} failed");
        }

        Suite("Startup", Startup);
        Suite("Windows endpoints", EndpointSimulation.Run);
        Suite("Codec routing", CodecSimulation.Run);
        Suite("Audio formats", FormatSimulation.Run);
        Suite("Device ID syntax", DeviceIds);
        Console.WriteLine($"Total: {total} checks, {failed} failed. Synthetic data only. No physical device compatibility inferred.");
        return failed == 0 ? 0 : 1;
    }

    // Exhaust the four-digit Realtek device ID field independently of the
    // capability tests. It exercises path parsing, not 65,536 hardware models.
    private static void DeviceIds(Action<string, string, string, string, bool> check)
    {
        const string start = @"{2}.\\?\hdaudio#func_01&ven_10ec&dev_";
        const string end = @"&subsys_12345678&rev_1001#test#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\rtlineinwave";
        for (int i = 0; i <= ushort.MaxValue; i++)
        {
            string id = i.ToString("x4");
            var found = WaveRtLine.ParseFilter(1, start + id + end);
            string expected = i is 0 or ushort.MaxValue ? "reject" : "10ec" + id;
            string actual = found?.Codec.ToString("x8") ?? "reject";
            check("Realtek HDA filter", "DEV_" + id, expected, actual, expected == actual);
        }
    }

    private enum Socket { Missing, SensedOutput, SensedInput, UnconfirmedOutput, UnconfirmedInput, Unsensed }
    private enum Line { None, Green, Blue, Duplicate, Disconnected, NoSensor }

    private static void Startup(Action<string, string, string, string, bool> check)
    {
        static Endpoint Direct(string name, Socket socket) => new(name, name, false)
        {
            OpenDirect = () => throw new InvalidOperationException("Attempted to start a synthetic device"),
            ManualOnly = socket is Socket.UnconfirmedOutput or Socket.UnconfirmedInput or Socket.Unsensed,
            PlugNotDetected = socket is Socket.UnconfirmedOutput or Socket.UnconfirmedInput,
            InInputMode = socket is Socket.UnconfirmedInput or Socket.SensedInput
        };
        static bool Sensed(Socket socket) => socket is Socket.SensedInput or Socket.SensedOutput;
        foreach (var front in Enum.GetValues<Socket>())
        foreach (var rear in Enum.GetValues<Socket>())
        foreach (var line in Enum.GetValues<Line>())
        foreach (bool builtIn in new[] { false, true })
        {
            var jacks = new List<Endpoint>();
            if (rear != Socket.Missing) jacks.Add(Direct("rear", rear));
            if (front != Socket.Missing) jacks.Add(Direct("front", front));
            if (builtIn) jacks.Add(Direct("internal", Socket.Unsensed) with { TemporarySpeaker = true });
            var rows = new List<JackRow>();
            var devices = new List<Endpoint>();
            if (line != Line.None)
            {
                for (int n = 0; n < (line == Line.Duplicate ? 2 : 1); n++)
                {
                    string id = $"line{n}";
                    var state = line == Line.Disconnected ? DeviceState.Unplugged : DeviceState.Active;
                    var port = new JackInfo(line == Line.Blue ? 0x019fffu : 0x00ff00u, 1, 1, 0, 0,
                        line != Line.Disconnected, line != Line.NoSensor);
                    rows.AddRange(JackInspector.Rows("Line In", id, state, [port],
                        @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0897\SIM"));
                    if (state == DeviceState.Active) devices.Add(new(id, "Line In", false));
                }
            }

            var report = JackInspector.Report(rows);
            var preferred = report.PreferredInput(devices);
            var chosen = MainWindow.ChooseInput(null, preferred, devices, jacks) ?? MainWindow.StartupJack(jacks, report);
            // Device order is rear first, matching the desktop priority for sensed green jacks.
            string expected = Sensed(rear) ? "rear" : Sensed(front) ? "front" :
                line is Line.Green or Line.Blue ? "line0" : line == Line.Duplicate ? "choose" :
                (front == Socket.UnconfirmedInput) == (rear == Socket.UnconfirmedInput) ? "choose" :
                front == Socket.UnconfirmedInput ? "front" : "rear";
            string scenario = $"front={front} rear={rear} line={line} internal={builtIn}";
            check("Default source", scenario, expected, chosen?.Id ?? "choose", expected == (chosen?.Id ?? "choose"));
            var previous = devices.Concat(jacks).Select(e => e.SelectionId).ToHashSet();
            foreach (var userChoice in jacks.Where(e => !e.TemporarySpeaker))
            {
                var refreshed = MainWindow.ChooseInput(userChoice, preferred, devices, jacks, previous);
                check("Keep selection", scenario + " selected=" + userChoice.Id, userChoice.Id, refreshed?.Id ?? "none",
                    refreshed == userChoice);
            }
        }
    }
}
