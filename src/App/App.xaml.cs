using System.Globalization;
using System.Windows;
using System.Windows.Interop;

namespace OrbitSoundCapture;

public partial class App : Application
{
    public App()
    {
        // Keep UI text and numeric readouts consistent across Windows display languages.
        var english = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentCulture = english;
        CultureInfo.DefaultThreadCurrentUICulture = english;
        CultureInfo.CurrentCulture = english;
        CultureInfo.CurrentUICulture = english;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--fan-check"])
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            Console.WriteLine(FanTelemetry.Read());
            Shutdown(0);
            return;
        }
        if (e.Args is ["--self-test"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int result = 1;
            try
            {
                var window = new MainWindow();
                new WindowInteropHelper(window).EnsureHandle();
                using var take = new Take();
                take.Append(Sound.Example());
                take.Seal();
                var input = take.Read(0, take.Count);
                var output = LocalEnhancer.Process(input, .50);
                if (input.Length == output.Length && output.All(float.IsFinite) && output.Any(x => Math.Abs(x) > .01))
                    result = 0;
                window.Close();
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError(ex.ToString()); }
            Shutdown(result);
            return;
        }
        if (MainWindow == null) new MainWindow().Show();
    }
}
