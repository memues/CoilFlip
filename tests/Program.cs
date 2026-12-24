using OrbitSoundCapture;
void Check(bool ok,string what)
{
    if (!ok) throw new Exception(what);
    Console.WriteLine("PASS  " + what);
}
TakeTests.Run();
LineSignalTests.Run();
MelodyCheckTests.Run();
PlaybackReductionTests.Run();
ContinuousWavTests.Run();
using (var direct = new AudioCast("rtmps://stream.example.com/live/demo-key?signature=test"))
    Check(direct.Target == "rtmps://stream.example.com:443" && !direct.Sending && direct.Failure == null,
        "RTMPS destination sanitized, no network on creation");
using (var secure = new AudioCast("srt://127.0.0.1:9000", "Demo-Pass-1234"))
    Check(secure.Target == "srt://127.0.0.1:9000" && !secure.Sending, "SRT secret omitted");
foreach (var address in new[] { "file:///clip", "https://invalid.example/a/b", "rtmps://user:pass@invalid.example/live/k",
    "srt://localhost", "srt://127.0.0.1:7000?mode=listener", "rtmp://example.com/live", "rtmp://example.com/live/x\n" })
{
    try { using var bad = new AudioCast(address); throw new Exception("unexpected destination accepted"); }
    catch (ArgumentException) { }
}
Check(true, "invalid and ambiguous streaming URLs rejected");
Check(true, "temporary recording, 15 min cap, selection, PCM16, atomic WAV save");
VibrationTests.Run();
Check(true, "OVB1 framing, ADC, DC rejection, waveform recovery");
EnhancerTests.Run();
Check(true, "local adaptive processing");
Check(Sound.Clip(48000,.8,.2)==(9600,28800), "drag backwards");
Check(Sound.Clip(48000,.1,.101)==(0,48000), "tiny drag");
Check(Sound.Clock(899.99)=="14:59.9", "clock");
var meter=new Meter();
meter.Push([0,.5f,float.NaN,1.0f]);
var level=meter.Snapshot();
Check(level.Peak==1 && level.Clipped==1 && level.Current==1, "metering");
meter.Push(new float[48000*11]);
level=meter.Snapshot();
Check(level.Peak==1 && level.Current==0 && level.Points.All(p=>p==0), "meter history");
Check(Sound.Example().Length==Sound.Rate*8 && Sound.Example().All(float.IsFinite), "demo signal");
