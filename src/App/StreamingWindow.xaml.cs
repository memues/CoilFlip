using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace OrbitSoundCapture;

public partial class StreamingWindow : Window
{
    private const string Caption = "Live stream  ·  CoilFlip";
    private const string IdleHint = "Enter an SRT URL to enable the passphrase field. RTMP is unencrypted.";
    private static readonly Brush Normal = Brushes.Lavender, Warning = Brushes.PeachPuff;
    private readonly Endpoint input;
    private readonly int channel;
    private readonly string channelLabel;
    private readonly LineInput line = new();
    private readonly Stopwatch time = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private AudioCast? stream;
    private bool prompting, cancelled, closing, clearing, sending;

    public StreamingWindow(Endpoint input, int channel, bool mono = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.LocalOnly) throw new ArgumentException("Streaming requires a Windows Line In.", nameof(input));
        if (channel is < 0 or >= LineInput.MaxChannels || (mono && channel != 0))
            throw new ArgumentOutOfRangeException(nameof(channel));
        InitializeComponent();
        this.input = input;
        this.channel = channel;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        channelLabel = mono ? "Mono" : LineInput.ChannelName(channel);
        Route.Text = "LINE IN     /     " + channelLabel.ToUpperInvariant() + "     /     MONO STREAM";
        SourceText.Text = "Input  ·  " + input.Label;
        timer.Tick += Tick;
        line.Failed += _ =>
        {
            if (stream != null)
                Finish(stream.Failure ?? "Line In was interrupted. Check the device and selected channel.", true);
        };
        Loaded += (_, _) => Address.Focus();
    }

    private void AddressChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || clearing || stream != null) return;
        // Inspect only the scheme. Avoid creating a managed copy of the URL on every keystroke.
        using var text = Address.SecurePassword;
        bool srt = false, plain = false;
        if (text.Length >= 6)
        {
            var buffer = Marshal.SecureStringToBSTR(text);
            try
            {
                bool Matches(string prefix)
                {
                    if (prefix.Length > text.Length) return false;
                    for (int i = 0; i < prefix.Length; i++)
                        if (char.ToLowerInvariant((char)Marshal.ReadInt16(buffer, 2 * i)) != prefix[i]) return false;
                    return true;
                }
                srt = Matches("srt://");
                plain = Matches("rtmp://");
            }
            finally { Marshal.ZeroFreeBSTR(buffer); }
        }
        Passphrase.IsEnabled = srt;
        Start.IsEnabled = text.Length > 0 && !prompting;
        if (srt) PhraseChanged(sender, e);
        else
        {
            Passphrase.Clear();
            SecurityHint.Foreground = plain ? Warning : Normal;
            SecurityHint.Text = plain ? "RTMP sends audio and the stream key without encryption. Use RTMPS if available." : IdleHint;
        }
    }

    private void PhraseChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || clearing || !Passphrase.IsEnabled) return;
        using var phrase = Passphrase.SecurePassword;
        SecurityHint.Foreground = phrase.Length == 0 ? Warning : Normal;
        SecurityHint.Text = (phrase.Length == 0 ? "SRT is unencrypted without a passphrase. " : "") +
            "Use 10–64 characters. Allowed characters include ASCII letters, digits and the symbols -_.~";
    }

    private void GainChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (GainText != null) GainText.Text = $"{e.NewValue:0} dB";
    }

    private void ClearFields()
    {
        clearing = true;
        try
        {
            Address.Clear();
            Passphrase.Clear();
            Passphrase.IsEnabled = Start.IsEnabled = false;
            SecurityHint.Text = IdleHint;
            SecurityHint.Foreground = Normal;
        }
        finally { clearing = false; }
    }

    private void Note(string message, bool warning = false)
    {
        Notice.Text = message;
        Notice.Foreground = warning ? Warning : Normal;
    }

    private void StartClick(object sender, RoutedEventArgs e)
    {
        if (prompting || closing || stream != null || !IsVisible || WindowState == WindowState.Minimized) return;
        int gain = (int)Gain.Value;
        AudioCast candidate;
        bool encryptedSrt;
        try
        {
            using var phrase = Passphrase.SecurePassword;
            encryptedSrt = Passphrase.IsEnabled && phrase.Length != 0;
            candidate = new AudioCast(Address.Password, encryptedSrt ? Passphrase.Password : null, gain);
        }
        catch (Exception)
        {
            // Neither parser nor encoder exception text is safe to display with user-supplied secrets.
            Note(Passphrase.IsEnabled
                ? "Enter the SRT host and port. If you use a passphrase, check its length and characters."
                : "Check the protocol and full stream URL. Include the stream key for RTMPS or RTMP.", true);
            return;
        }

        prompting = true;
        cancelled = false;
        ClearFields();
        try
        {
            string target = candidate.Target;
            bool srt = target.StartsWith("srt://", StringComparison.Ordinal);
            bool plain = target.StartsWith("rtmp://", StringComparison.Ordinal) || (srt && !encryptedSrt);
            string security = srt
                ? encryptedSrt ? "SRT encrypts audio using your passphrase." : "SRT sends audio without encryption when you omit the passphrase."
                : plain ? "RTMP sends audio and the stream key without encryption." : "RTMPS uses TLS to encrypt the connection.";

            string question = $"Destination  ·  {target}\nLine In  ·  {channelLabel}  ·  {gain} dB\n\n" +
                "CoilFlip will send everything this channel picks up, including room sounds. " +
                "The receiver can record and share the audio.\n\n" + security +
                "\nOther users on this computer may see the key or passphrase in the FFmpeg command line.\n\n" +
                "Use your own test audio. Never stream other people’s voices.\n\n" +
                "Start streaming to your private receiver?";
            var result = MessageBox.Show(this, question, "Confirm live stream", MessageBoxButton.YesNo,
                plain ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No);
            if (cancelled || closing || !IsVisible || WindowState == WindowState.Minimized) return;
            if (result != MessageBoxResult.Yes)
            {
                Note("Stream canceled. The URL and passphrase have been cleared.");
                Address.Focus();
                return;
            }

            // Confirm that the originally selected physical jack and channel still exist
            // before launching the encoder. LineInput also rechecks during capture.
            if (LineInput.Describe(input).Channels <= channel)
            {
                Note("The selected channel is unavailable on this input. Choose another channel in the main window.", true);
                return;
            }
            if (cancelled || closing || WindowState == WindowState.Minimized) return;
            stream = candidate;
            LiveInfo.Text = $"Line In  ·  48 kHz mono  ·  {gain} dB";
            LiveTransport.Text = security;
            LiveTransport.Foreground = plain ? Warning : Normal;
            TargetText.Text = "Destination  ·  " + target;
            TargetText.Visibility = LivePanel.Visibility = Stop.Visibility = Visibility.Visible;
            Setup.Visibility = Start.Visibility = Visibility.Collapsed;
            Stop.Focus();
            sending = false;
            Title = "● Connecting  ·  " + Caption;
            Status.Text = "Connecting";
            Led.Fill = Warning;
            Elapsed.Text = "00:00:00";
            Note("Opening Line In and connecting to the server through FFmpeg.");
            candidate.Start();
            line.Start(input, Forward, channel);
            time.Restart();
            timer.Start();
        }
        catch (FileNotFoundException) { Finish("FFmpeg was not found. Check your installation and PATH.", true); }
        catch (Exception)
        {
            Finish(stream?.Failure ?? (stream == null
                ? "Could not verify the physical Line In. Check the device connection."
                : "Could not start streaming. Check Line In and your FFmpeg installation."), true);
        }
        finally
        {
            prompting = false;
            if (!ReferenceEquals(stream, candidate)) candidate.Dispose();
        }
    }

    private void Forward(float[] samples) => Volatile.Read(ref stream)?.Append(samples);

    private void Tick(object? sender, EventArgs e)
    {
        if (stream == null) return;
        if (stream.Failure is string error) { Finish(error, true); return; }
        ShowElapsed();
        if (sending || !stream.Sending) return;
        sending = true;
        Title = "● Live  ·  " + Caption;
        Status.Text = "Sending audio";
        Led.Fill = Brushes.LightCoral;
        Note("FFmpeg is sending audio. Check your receiver to confirm that the audio is arriving.");
    }

    private void ShowElapsed()
    {
        var elapsed = time.Elapsed;
        Elapsed.Text = $"{(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    private void Finish(string message, bool warning = false)
    {
        cancelled = true;
        timer.Stop();
        time.Stop();
        ShowElapsed();
        var session = Interlocked.Exchange(ref stream, null);
        try { line.Stop(); }
        finally
        {
            try { session?.Dispose(); }
            catch (Exception)
            {
                message = "Audio input stopped. Check that FFmpeg has exited.";
                warning = true;
            }
        }
        ClearFields();
        Title = Caption;
        Status.Text = warning ? "Stream error" : "Offline";
        Led.Fill = warning ? Warning : Brushes.LightSteelBlue;
        TargetText.Text = "";
        TargetText.Visibility = LivePanel.Visibility = Stop.Visibility = Visibility.Collapsed;
        Setup.Visibility = Start.Visibility = Visibility.Visible;
        Note(message, warning);
        if (!closing && WindowState != WindowState.Minimized) Address.Focus();
    }

    private void StopClick(object sender, RoutedEventArgs e) => Finish("Stream stopped. Enter the URL again to start another stream.");
    private void Dismiss(object sender, RoutedEventArgs e) => Close();

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (stream != null) Finish("Stream stopped.");
        else Close();
    }

    private void OnWindowState(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && !closing)
            Finish("Minimizing the window stopped the stream and cleared the URL and passphrase.");
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        closing = true;
        Finish("Stream off.");
        line.Dispose();
    }
}
