using OrbitSoundCapture;

// Exercise the desktop input pipeline without resolving any Windows device or changing a pin.
internal static class RearGreenTests
{
    private static readonly RealtekFilter Board = new("simulated", 0x10ec0897, 0x104387fb, 0x1004);
    internal static readonly Endpoint Rear = new RealtekJack(Board, 0, 1, 0x14, 0x01014010).Endpoint();
    internal static readonly Endpoint Front = new RealtekJack(Board, 0, 1, 0x1b, 0x02214020).Endpoint();

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("Rear green test failed · " + message);
    }

    private sealed class FakeLine(bool fail = false) : IDirectLine
    {
        // Two interleaved PCM16 frames: (-1, 0.5) and (0.25, -0.125).
        private static readonly byte[] Packet = [0, 128, 0, 64, 0, 32, 0, 240];
        public int BufferSize => Packet.Length;
        public int Opens, Reads, Closes;
        public Thread? Owner;
        public ApartmentState Apartment;
        public bool WrongThread;

        public void Open()
        {
            Opens++;
            Owner = Thread.CurrentThread;
            Apartment = Owner.GetApartmentState();
            if (fail) throw new InvalidOperationException("Synthetic pin unavailable");
        }

        public int Read(byte[] buffer)
        {
            WrongThread |= Owner != Thread.CurrentThread;
            if (Reads++ != 0) return 0;
            Packet.CopyTo(buffer, 0);
            return Packet.Length;
        }

        public void Dispose()
        {
            WrongThread |= Owner != Thread.CurrentThread;
            Closes++;
        }
    }

    private static Endpoint Synthetic(FakeLine fake) =>
        new("offline-test", "Synthetic stereo", false) { OpenDirect = () => fake };

    private static void CheckOutputEligibility()
    {
        const uint plugged = 0x80000000;
        static bool Rear(uint config = 0x01014010, uint caps = 0x1003e,
            uint sense = plugged, uint control = 0x40) =>
            AnalogJacks.Eligible(0x14, config, caps, sense, control);

        Check(Rear() && Rear(control: 0x20), "rear output remains eligible after conversion");
        Check(AnalogJacks.Eligible(0x1b, 0x02214020, 0x1373e, plugged, 0xc0), "front headphones");
        Check(AnalogJacks.Eligible(0x1a, 0x0181303f, 0x3736, plugged, 0x40), "blue retasked as speaker");
        Check(!AnalogJacks.Eligible(0x1a, 0x0181303f, 0x3736, plugged, 0x20), "ordinary blue line input");
        Check(!AnalogJacks.Eligible(0x18, 0x01a19030, 0x3736, plugged, 0x24), "microphone with bias");
        Check(!Rear(sense: 0) && !Rear(sense: uint.MaxValue), "unplugged and failed sense");
        Check(!Rear(caps: 0x1001e), "output lacks input capability");
        Check(!Rear(config: 0x01451010), "optical S/PDIF output");
        Check(!Rear(config: 0x90170110), "fixed internal speaker");
        Check(!Rear(config: 0x411111f0), "unconnected pin");
        Check(AnalogJacks.Eligible(0x15, 0x01011012, 0x36, plugged, 0x40), "rear surround");
        Check(AnalogJacks.Eligible(0x16, 0x01016011, 0x36, plugged, 0x40), "center and subwoofer");
        Check(AnalogJacks.Eligible(0x17, 0x01012014, 0x36, plugged, 0x40), "side surround");
        Check(!AnalogJacks.Eligible(0x18, 0x01a19030, 0x3736, plugged, 0x20), "ordinary mic excluded");
        Check(AnalogJacks.Eligible(0x18, 0x01a19030, 0x3736, plugged, 0x40), "shared jack in speaker mode");
        Check(!AnalogJacks.Eligible(0, 0x01014010, 0x1003e, plugged, 0x40), "invalid pin excluded");
        Check(AnalogJacks.Eligible(0x21, 0x03211020, 0x1003e, 0x8000007f, 0xc0), "side jack with impedance");
        Check(!AnalogJacks.Eligible(0x21, 0x03211020, 0x1001c, plugged, 0xc0), "output-only headphone jack");
        var side = new RealtekJack(Board with { Codec = 0x10ec0295 }, 2, 1, 0x21, 0x03211020).Endpoint();
        Check(side.Label.Contains("Left black") && side.Label.Contains("0295") && side.Id != Front.Id,
            "plug identities include codec and position");
    }

    public static void Run()
    {
        CheckOutputEligibility();
        Check(Rear.Id != Front.Id, "independent physical jack identities");
        foreach (var green in new[] { Rear, Front })
        {
            Check(green is { IsDefault: false, OpenDirect: not null }, "dedicated analog input factory");
            Check(new Endpoint(green.Id, green.Label, false).OpenDirect == null, "identifiers cannot opt in");
        }

        foreach (bool pair in new[] { true, false })
        {
            var fake = new FakeLine();
            var input = Synthetic(fake);
            var format = LineInput.Describe(input);
            Check(format.Channels == 2 && format.Description.Contains("48") && fake.Opens == 0,
                "stereo format without opening the device");

            using var delivered = new ManualResetEventSlim();
            using var line = new LineInput();
            List<float> left = [], right = [];
            void Receive(float[] block) { right.AddRange(block); delivered.Set(); }
            if (pair) line.StartPair(input, left.AddRange, Receive);
            else line.Start(input, Receive, 1);
            Check(delivered.Wait(TimeSpan.FromSeconds(5)), "worker delivered audio");
            line.Stop();
            line.Stop();
            Check(right.SequenceEqual([.5f, -.125f]), "right samples");
            Check(pair ? left.SequenceEqual([-1f, .25f]) : left.Count == 0, "left samples");
            Check(fake.Opens == 1 && fake.Closes == 1 && !line.Running, "one open and one close");
            Check(!fake.WrongThread && fake.Owner != Thread.CurrentThread && fake.Apartment == ApartmentState.STA,
                "single dedicated STA worker");
        }

        var failed = new FakeLine(fail: true);
        using var notified = new ManualResetEventSlim();
        using var capture = new LineInput();
        Exception? problem = null;
        int blocks = 0;
        capture.Failed += ex => { problem = ex; notified.Set(); };
        capture.Start(Synthetic(failed), _ => blocks++, 0);
        Check(notified.Wait(TimeSpan.FromSeconds(5)), "propagate failure");
        capture.Stop();
        Check(problem?.Message == "Synthetic pin unavailable" && blocks == 0 &&
            failed is { Opens: 1, Reads: 0, Closes: 1 }, "failed open releases device without fallback");

        var invalid = new FakeLine();
        foreach (int channel in new[] { -2, 2 })
        {
            try
            {
                capture.Start(Synthetic(invalid), _ => blocks++, channel);
                throw new InvalidOperationException("Invalid direct channel accepted.");
            }
            catch (ArgumentOutOfRangeException) { }
        }
        Check(invalid.Opens == 0 && blocks == 0, "stereo channel bounds before device access");
        Console.WriteLine("PASS  analog jack identities, stereo routing and fail-closed capture");
    }
}
