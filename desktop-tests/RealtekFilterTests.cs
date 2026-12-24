using OrbitSoundCapture;

// Artificial endpoint paths and KS pin properties only. No registry, driver or audio access.
internal static class RealtekFilterTests
{
    private const string Line = @"{2}.\\?\hdaudio#func_01&ven_10ec&dev_0897&subsys_104387fb&rev_1004#" +
        @"4&12abc34&0&0001#{6994ad04-93ef-11d0-a3cc-00a0c9223196}\rtlineinwave";

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Realtek line filter test failed · " + message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Realtek line filter should reject " + message);
    }

    public static void Run()
    {
        var tested = new RealtekFilter(Line[4..], 0x10ec0897, 0x104387fb, 0x1004);
        Check(WaveRtLine.ParseFilter(1, Line) == tested && WaveRtLine.ParseFilter(8, Line) == tested,
            "active and unplugged Realtek line filters");
        var alternate = Line.Replace("0897", "1220").Replace("104387fb", "1458a182")
            .Replace("1004", "1011").ToUpperInvariant();
        var expected = new RealtekFilter(alternate[4..], 0x10ec1220, 0x1458a182, 0x1011);
        Check(WaveRtLine.ParseFilter(1, alternate) == expected, "different model, revision and subsystem");
        Check(WaveRtLine.ParseFilter(1, Line.Replace("1004", "1005"))?.Revision == 0x1005,
            "same codec with another revision");
        foreach (int state in new[] { 0, 2, 4, 9, 15, -1 })
            Check(WaveRtLine.ParseFilter(state, Line) == null, "disabled, absent or ambiguous state");
        foreach (string? malformed in new string?[]
        {
            null, "", Line[4..], Line.Replace("{2}.", "{1}."), Line.Replace("func_01", "func_02"),
            Line.Replace("hdaudio", "usb"), Line.Replace("hdaudio", "bthenum"), Line.Replace("hdaudio", "root"),
            Line.Replace("10ec", "10de"), Line.Replace("0897", "0000"), Line.Replace("0897", "ffff"),
            Line.Replace("0897", "897"), Line.Replace("0897", "089g"), Line.Replace("0897", "0897a"),
            Line.Replace("104387fb", "ffffffff"), Line.Replace("104387fb", "00000000"),
            Line.Replace("104387fb", "104387f "), Line.Replace("&rev_1004", ""), Line.Replace("1004", "ffff"),
            Line.Replace("4&12abc34&0&0001", ""), Line.Replace("4&12abc34", @"..\another"),
            Line.Replace("4&12abc34", "4#_fake"), Line.Replace("4&12abc34", "4\0abc"),
            Line.Replace("6994ad04", "6994ad05"), Line.Replace("rtlineinwave", "rtmicwave"),
            Line.Replace("rtlineinwave", "rtspdifwave"), Line + "\n", Line + @"\more"
        }) Check(WaveRtLine.ParseFilter(1, malformed) == null, "unsupported path or invalid identity");

        Check(WaveRtLine.SelectFilter([(2, Line), (1, null), (8, alternate)]) == expected,
            "only one supported endpoint");
        Reject(() => WaveRtLine.SelectFilter([(1, Line), (8, alternate)]), "multiple line filters");
        Reject(() => WaveRtLine.SelectFilter([(1, Line), (1, Line)]), "duplicate endpoints");
        Reject(() => WaveRtLine.SelectFilter([(2, alternate), (4, Line)]), "no usable filters");

        (int, int)[] pins = [(1, 1), (2, 0), (2, 3), (2, 2)];
        Check(WaveRtLine.SelectCapturePin(pins.Length, i => pins[i]) == 2, "one capture sink");
        Check(WaveRtLine.SelectCapturePin(1, _ => (2, 1)) == 0, "capture sink at index zero");
        Reject(() => WaveRtLine.SelectCapturePin(2, _ => (2, 1)), "multiple capture sinks");
        Reject(() => WaveRtLine.SelectCapturePin(1, _ => (2, 4)), "bridge pin");
        Reject(() => WaveRtLine.SelectCapturePin(1, _ => (1, 1)), "playback pin");
        Reject(() => WaveRtLine.SelectCapturePin(0, _ => (2, 1)), "empty pin list");
        Reject(() => WaveRtLine.SelectCapturePin(65, _ => (2, 1)), "oversized pin list");
        Console.WriteLine("PASS  Realtek Line In identity, revisions and ambiguous filters or pins");
    }
}
