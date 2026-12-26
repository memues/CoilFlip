# CoilFlip

**[1.7 Preview 5](https://github.com/memues/CoilFlip/releases/tag/v1.7.0-preview.5)** preselects a recording input when it can identify one. The **5 s test** checks both sides separately in **Auto** and selects the side that responded. [Read the test result](#reading-the-5-s-test) · [Check a front-panel plug](#when-the-plug-is-not-detected).

The government level hackers had this ability long time ago. Now It's publicly shared by me. You can record from headphones and speakers thats plugged into analog input or output without needing to a microphone.

**Record a melody through a pair of wired headphones, without a separate microphone.** CoilFlip is a Windows app that records the tiny voltage a passive headphone or speaker driver generates when sound moves its diaphragm. Even a switchable output needs a physical path back to an analog input.

[Download 1.7 Preview 5 for Windows x64](https://github.com/memues/CoilFlip/releases/download/v1.7.0-preview.5/CoilFlip-v1.7.0-preview.5-win-x64.zip) · [Stable 1.6.1](https://github.com/memues/CoilFlip/releases/tag/v1.6.1) · [Hear both WAV files](#compare-the-melody-and-the-recording) · [Check Realtek support](#realtek-compatibility) · [Try it](#try-it-in-five-steps) · [Patreon](https://www.patreon.com/gargamelus)

![Waveforms from the two WAV files. The detector matched 13 of 16 notes in the earpiece recording, missing notes 1, 5 and 16.](docs/melody.svg)

A TV played an eight-second tune a few centimetres from the right earpiece. Only the headphones’ speaker plug was connected to the PC’s **blue Line In**. CoilFlip detected **13 of 16 notes** in the recording. You can compare the two files below without installing anything.

## Open source and downloads

The Windows desktop app, CLI, audio library and tests on this branch are available under the [MIT License](LICENSE). [Build from source](#build-from-source) · [Code signing policy](CODE_SIGNING.md) · [Privacy](PRIVACY.md)

**[1.7.0-preview.5](https://github.com/memues/CoilFlip/releases/tag/v1.7.0-preview.5)** shows the jack direction separately from plug detection and rejects conflicting digital labels on analog Line In devices. It uses your existing Windows and Realtek audio drivers. There is no driver installer or administrator prompt. Both EXEs are unsigned and Windows SmartScreen may show a warning. [Check the ZIP checksum](https://github.com/memues/CoilFlip/releases/download/v1.7.0-preview.5/SHA256SUMS.txt) or [build from source](#build-from-source).

The stable [1.6.1 release](https://github.com/memues/CoilFlip/releases/tag/v1.6.1) retains its [original terms](https://github.com/memues/CoilFlip/blob/v1.6.1/TERMS.md) and [earlier controls](https://github.com/memues/CoilFlip/blob/v1.6.1/README.md).

Use your own test sounds in a controlled space. Avoid recording other people and stop if a conversation enters the recording. See the [responsible use guide](TERMS.md).

## When the plug is not detected

At startup, CoilFlip prefers a detected external jack or a verified line input. If neither is available, Preview 5 looks for a single reversible green Realtek jack already in **Input mode** whose sensor cannot confirm the plug. It preselects that jack. If several qualify, the app leaves the choice to you. Opening CoilFlip does not change the jack direction or start recording.

Check the selected jack in **Speaker**. For passive headphones connected to the case, choose **Front green · Realtek …**. Use **Rear green** for the rear green socket. To change the selection, use the drop-down or open **Jack check**, choose the correct row and click **Use input**.

**Input mode** means the codec has configured the jack for recording. **Output → Input** means the jack can switch when a test or recording starts. **Plug detected** requires a positive reading from the physical sensor. **Check connection** means you need to verify the plug yourself, even if CoilFlip preselected the jack.

Stop playback. Choose **5 s test** and confirm the physical connection. In a private space, keep quiet for two seconds and hum softly near the earpiece for the last three seconds. A steady noise floor alone cannot prove acoustic pickup. If the signal does not respond, check the front panel cable and try a physical Line In with a compatible passive headphone.

The desktop app asks again before each test or local recording (up to 60 seconds). Press **Stop** before unplugging. The jack stays in input mode. A driver reset or reconnect can restore playback. There is no automatic microphone fallback. This mode cannot stream or record indefinitely.

An ALC897 front jack delivered samples on both channels while the sensor reported no plug. A stream can contain only electrical noise, even with a detected plug. Acoustic pickup through the earpiece on that front jack remains unverified.

<details>
<summary>See startup selection and Jack check with simulated front and rear jacks</summary>

![Front green is selected on startup because it is the only green jack in input mode. Recording has not started.](docs/startup.png)

![Jack check highlights Front green and offers Rear green as another choice](docs/check-plug.png)

</details>

## Reading the 5 s test

Choose **Auto** for a stereo input. Keep the earpiece still in a quiet room for two seconds. When **Hum now** appears, make a steady sound close to the earpiece for three seconds. The app compares each side with its own background level. Each arrow shows the change from quiet to test in dBFS. A value closer to zero means a stronger signal.

- **Passed** means the level rose clearly. The app selects that side for the next recording. Choose **Auto** again to compare both sides or select a fixed channel yourself. The test does not establish what made the sound.
- **No clear response** means the recording did not pass. A flat reading can be electrical noise. Check the physical connection, any inline volume control and the selected input. Try a known working passive pair or a dedicated Line In. Avoid powered outputs.
- **No signal** means a regular recording received silence or a constant value. **No recording** means no samples arrived. Check the error shown below the waveform.

For an unconfirmed green headphone jack, the confirmation window may offer **Try extra input gain**. This optional setting raises hardware gain by up to 24 dB for that take, subject to codec limits. It can amplify noise or cause clipping. CoilFlip attempts to restore the prior gain when the stream closes, provided the driver still owns the same route. The jack stays in input mode.

The test keeps one mono take for **Play** or **Save WAV**. To keep a file, click **Save WAV** before clearing the take or starting another recording.

## Front panels and laptops

Open **Speaker → Jack check**, choose a row and click **Use input**. Selection alone leaves the hardware unchanged. Check the input name on the main screen before starting the **5 s test**.

| What you want to record | What to select |
| --- | --- |
| A case front panel, side jack or analog dock | Look for **Line In** or **Analog in** for a line or AUX source. For passive headphones on a reversible Realtek jack, choose **Output → Input**. If the row says **Plug unknown**, check the cable and select the jack manually. |
| An external microphone or headset | Select **Mic jack** or **Headset mic** manually. The jack may supply bias voltage. Connect only a compatible microphone or headset. CoilFlip never selects a microphone automatically. |
| Sound near a laptop speaker | Stop PC playback. Look for **Speaker pickup** or **Speaker feed** and follow the [built-in speaker test](#built-in-speaker-test). Some laptops expose neither. |
| Sound played by apps on the laptop | Click **Select PC playback** when available, or choose the speakers under **Audio output**. Press **Start recording**. This records the PC audio mix, including other apps. It cannot pick up room sounds. |

The new Windows inputs require an active recording device with a matching analog connector on an HDAUDIO, INTELAUDIO or PCI controller. A front panel cable alone cannot create a path the board or driver lacks. All new sources are local only. Streaming still requires a verified **Line In**.

<details>
<summary>See the front panel and built-in speaker controls with simulated devices</summary>

![Jack check with a front jack without plug detection, a built-in speaker candidate and a connected front AUX input](docs/front-panel.png)

![Manual built-in speaker selection before the recording prompt](docs/speaker-experiment.png)

</details>

### Built-in speaker test

1. Stop playback and close other recording apps. Under **Speaker**, manually select **Built-in speaker · Realtek … · experimental** or a driver-provided **Speaker feed**, if available.
2. Choose **5 s test**. The experimental Realtek mode asks for confirmation each time and temporarily disables speaker playback. Stay quiet for two seconds, then make a soft sound near the speaker when prompted. Keep PC playback stopped. A **Speaker feed** or **Headphone feed** may carry only [PC playback](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/topology-pins). A signal alone cannot prove pickup through the speaker.
3. The temporary Realtek mode also allows **Start recording** for up to 60 seconds. Press **Stop** or Esc to finish. CoilFlip attempts to restore speaker playback on stop or failed startup unless the device or route changed. If restoration fails, check the output in Windows and restart the audio device. Unlimited recording, Music test, Compare channels, Reduce playback and streaming are unavailable in this mode.

The desktop experiment requires one matching active integrated Realtek speaker, a fixed bidirectional analog pin without EAPD amplifier control, bridge drive (BTL) or microphone bias, an isolated recording path to an analog-to-digital converter, the Realtek Line In filter and idle playback converters. Board wiring can still block a signal. **The built-in speaker paths were tested with simulated devices. No physical laptop speaker has been verified.**

## Compare the melody and the recording

| WAV file | Duration | What you hear |
| --- | ---: | --- |
| [Test melody](https://github.com/memues/CoilFlip/releases/download/v1.6.1/reference.wav) | 8 s | The 16 notes played through a TV speaker. |
| [Headphone recording](https://github.com/memues/CoilFlip/releases/download/v1.6.1/line-in.wav) | 11 s | The right earpiece of a passive pair of headphones connected to a physical Line In. The melody starts around 2.36 s. |

Start at low volume. Listen for the melody under the background noise. The chart aligns the reference with seconds 2.36–10.36 of the recording. Each row has its own vertical scale. A check mark means the detector found a distinct attack at the expected pitch. A dash means it did not. The recording was processed with a 30 Hz high-pass filter and up to 60 dB of gain, with peaks capped at 80% of full scale. No reference audio was mixed in. Both WAVs are mono, 48 kHz, 16-bit PCM.

[Browse both WAV files on GitHub](https://github.com/memues/CoilFlip/tree/main/samples) · [Try reducing the playback signal](#reduce-playback-in-a-line-in-recording)

Using headphones as a microphone might sound like something out of a story about state-sponsored hackers. You can see the same principle in a [University of Iowa physics demonstration](https://instructional-resources.physics.uiowa.edu/3e3020-reciprocity-speaker-microphone-microphone-speaker). Sound moves the coil in a magnetic field, and the earpiece itself acts as the sensor. The result above measures one close-range melody test. It says nothing about speech intelligibility or pickup at a distance.

## Realtek compatibility

CoilFlip checks how each external jack connects to the Realtek HD Audio codec. This expands experimental jack switching beyond the ALC897. Support depends on the board wiring and driver.

| What you connect | What CoilFlip does |
| --- | --- |
| A compatible external output with plug detection | Selects the newly connected jack while **Speaker** is active and idle. The jack switches to input only when you start a recording or test. |
| A standard analog Line In | The app prefers one verified green Line In when no switchable jack is detected. The preview can also select a single confirmed external analog line input. Choose another input in **Jack check**. |
| An output without a recording path | Leaves it alone. HDMI, USB and S/PDIF are excluded from switching. Built-in speaker testing is a separate, manual preview feature. |

**What we tested.** On an ASUS PRIME B650M-R with an ALC897, an earlier rear green test returned data from both channels with no external signal connected. The 1.6.0 detection logic was checked on that board without starting a recording. Tests for other codec layouts used simulated devices. The melody above came from the **blue Line In**.

<details>
<summary>See Jack check and automatic Line In selection</summary>

These examples use simulated devices. In the first, Windows reports a rear green output and CoilFlip finds a candidate in **Speaker**. The second shows a separate system with a single connected Realtek Line In.

![Jack check identifying the rear green Realtek jack under Speaker](docs/realtek-jacks.png)

![A blue Realtek Line In selected automatically in Speaker](docs/realtek-line-in.png)

</details>

## Try it in five steps

**Playback defaults.** The desktop app opens with **Playback volume at 100%** and **Post-recording gain at +60 dB**. Start with your speakers or headphones turned down. You can lower both sliders at any time while idle. Clearing a take keeps your settings until you close the app.

**Using an analog output as an input?** On a compatible Realtek HD Audio PC, follow the [automatic jack setup](#automatic-analog-input-on-compatible-realtek-hd-audio-pcs). For a standard Line In, use the steps below.

1. Download the Windows x64 ZIP under **Assets** and extract it. Open `CoilFlip.exe`. The desktop app and CLI are in English. Both include the .NET runtime and are unsigned. The ZIP also includes both WAV files in the `samples` folder. You can check the ZIP with `Get-FileHash` in PowerShell and compare it with `SHA256SUMS.txt`.
2. To try the waveform without recording, choose **Open sample**, then **Play**. Drag across the waveform to select a segment. Double-click to select all.
3. For a physical test, plug the speaker lead of a passive pair of dynamic headphones into **Line In**, usually light blue. Disconnect any detachable mic. Use only a compatible passive driver isolated from amplifiers. Never connect an amplifier’s speaker output. Powered speakers, Bluetooth and USB headphones do not work as passive pickups.
4. In **Speaker**, check the selected input. To choose another input, open **Jack check**, select the active row and click **Use Line In** (**Use input** in the preview). Leave **Channel** on **Auto** or **Mono**. For the **5 s test**, stay quiet for two seconds, then hum softly near the driver for three seconds.
5. Place that earpiece a few centimetres from a separate speaker. Choose the speaker under **Playback device**, start at low volume and open **Music test**. The app records for about 11 seconds, stops input, then plays the amplified capture without adding the reference tune. Closing the test window discards the take.

<details>
<summary>View the speaker and test windows</summary>

The first screen shows the built-in synthetic melody. The second shows an idle session with a green Line In selected. Device labels are examples.

![CoilFlip showing the eight-second synthetic test melody](docs/sample.png)

![Speaker settings with an example green Line In](docs/line.png)

![Compare channels before recording](docs/channels.png)

![Play the melody and hear the Line In recording](docs/music.png)

</details>

## Defaults for different speakers

**Auto** uses the only channel on mono inputs. On stereo or multichannel inputs it checks the first pair every 100 ms and follows one side at a time. It favors a clear level increase and gives less weight to clipped signals and strong mains hum. Selecting one side avoids cancellation when the two channels have opposite polarity. Auto can switch during a recording, and a louder noise can still win. For a repeatable measurement, choose a fixed channel.

**Compare channels** checks the first pair for ten seconds. Follow the prompts for each earpiece. For one passive speaker, repeat the same sound twice. A clear result offers **Use Left** or **Use Right**. The choice takes effect only when you accept it. You can also select any available channel from 1 to 64 on a verified Line In.

The device must provide an electrical path from a passive speaker coil to Line In. An analog plug alone cannot guarantee pickup. Powered speakers, active electronics and some headset wiring can block this path. Never feed an amplifier’s speaker output into Line In. Start playback at low volume.

## Which jack works?

### Automatic analog input on compatible Realtek HD Audio PCs

1. Open **CoilFlip → Speaker**. Plug in passive wired headphones. While the window is active and idle, CoilFlip selects the newly connected analog output. If several are already connected at launch, it prefers **Rear green** when available. You can pick another jack from the list. Leave **Channel** on **Auto**.
2. Check the jack name and choose **Start recording** or **5 s test**. Only the selected jack switches to input when you start a recording or test. Playback through that jack stops. For playback, CoilFlip looks for a separate device such as USB or HDMI.
3. Choose **Stop → Save WAV** to keep your recording as 48 kHz mono. Unplugging a sensed jack stops capture. For **Check connection** or **Plug unknown**, stop manually before unplugging. **The external jack stays in input mode after Stop or exit.** Reconnecting the plug, restarting the computer or resetting the driver can restore playback. Use passive headphones only. Never connect a powered source to a switchable output.

Example with simulated device information and an independent HDMI playback device.

![CoilFlip ready with Rear green automatically selected](docs/analog-jacks.png)

**Jack check** lists compatible connected outputs separately from the roles Windows reports. Open **Speaker** to see the selected jack. Shared surround jacks qualify when assigned to playback or when still connected after CoilFlip switched them to input.

The desktop app needs a bidirectional external analog jack, compatible Realtek HD Audio driver controls and a stereo 48 kHz recording path. Detecting a new connection requires a plug sensor. See [startup selection](#when-the-plug-is-not-detected) if the sensor cannot confirm the plug. CoilFlip verifies which recording converter starts and checks the path during capture. A busy or ambiguous path can stop a test. Use a separate playback device for **Music test**.

Jack switching works in the local desktop recorder and tests. CoilFlip installs no driver and creates no Windows recording endpoint. The CLI uses Windows recording devices.

### Standard Windows Line In

**A green plug can be detected even when the jack only supports playback.** If the jack does not appear as a recording input under **Speaker**, use a verified Line In.

On launch or refresh, CoilFlip checks for a single connected green 3.5 mm Line In, then a single confirmed external line input. The v1.6.1 fallback requires Realtek. If the driver cannot [detect a plug](https://learn.microsoft.com/en-us/windows/win32/api/devicetopology/ns-devicetopology-ksjack_description), or several inputs qualify, select the device manually. Launch and refresh never start a recording or change jack direction.

Hardware support varies. The [HP dc5750 manual, PDF page 9](https://h10032.www1.hp.com/ctg/Manual/c00765934.pdf#page=9) describes reassignment of the green output to Line In. The [ASUS PRIME B650M-R manual, PDF page 17](https://dlcdnets.asus.com/pub/ASUS/mb/SocketAM5/PRIME_B650M-R/E22817_PRIME_B650M-R_UM_WEB.pdf?model=PRIME+B650M-R#page=17) lists its rear green jack as an output in all four speaker configurations. These are examples of manufacturer documentation. The HP system was not tested with CoilFlip.

A [moving coil](https://www.mouser.com/pdfDocs/ChoosingTheRightMicrophone-2.pdf) can generate a small voltage when sound moves its diaphragm. The earpiece itself acts as the acoustic sensor. Device names come from Windows and may appear in your system language. A Line In selection never falls back to a microphone.

Open **Speaker → Jack check** to see which ports the audio driver reports. This uses [Windows jack information](https://learn.microsoft.com/en-us/windows/win32/api/devicetopology/nn-devicetopology-iksjackdescription) without recording audio or changing your settings. Move the plug and press **Refresh** or **F5** to check the connection again.

| What you see | What to do |
| --- | --- |
| Green · Output | Check **Speaker** for a compatible analog input first. If the manufacturer’s audio console offers **Line In** for this exact jack, select it there and refresh. Otherwise use the physical Line In, usually light blue. |
| Green or blue · Line In | Select the active row, click **Use Line In** (**Use input** in the preview), choose a channel and run the **5 s test**. |
| Check connection | Confirm that passive headphones are plugged into that exact green jack, then follow the [manual check](#when-the-plug-is-not-detected). |
| Unknown color or plug unknown | The driver does not report this information. Check the physical label and the manufacturer’s manual. |
| Shared input | The driver maps several jacks to one device. Jack check cannot select an individual socket. |

Simulated example with external jacks and an integrated speaker output.

![Jack check showing an integrated output, a green output and a blue Line In](docs/jacks.png)

A jack needs a physical path to the sound card’s analog-to-digital converter. CoilFlip cannot add one or reassign a jack by changing its name. Some drivers keep a name such as **Green Jack** after reassignment. CoilFlip accepts that name only when Windows also identifies a physical line input and the adapter reports a single matching green 3.5 mm jack. Some surround configurations use the blue jack for playback. Check the stereo setting if Line In is missing.

If the jack stays an output, **Audio output** uses [Windows loopback](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) to record the digital mix sent to a playback device for up to 15 minutes. This can include other applications. It cannot measure the room. **Vibration** is a separate, optional hardware mode for a compatible external sensor board. The board and firmware are outside this package.

Results vary with coil sensitivity, input electronics, room noise and distance. A note match tells you the signal contained energy near that note. It cannot prove the acoustic path or establish speech intelligibility. Gain also raises noise.

### Rear green jacks and built-in speakers

Run these checks from the extracted folder. They read Windows connector details without playing or recording audio. You can also open **Speaker → Jack check** and press **Refresh**.

```powershell
.\coilflip-cli.exe jacks --rear-green
.\coilflip-cli.exe jacks --speakers
```

- **Rear green** lists only external green 3.5 mm connectors reported at the rear. Code 0 means one connected Line In was identified. Code 3 means no unique input was confirmed. Output and input rows can refer to different sockets. Even a jack that can switch roles may support only one direction at a time.
- **Built-in speakers** reports integrated, external, shared or unknown playback connections from [Windows jack descriptors](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/ksjack-description). Integrated describes the device reported by the driver, which may be a peripheral. The preview lists any separate Windows speaker feed with its own input ID. These checks read only metadata. They cannot establish acoustic pickup.

CoilFlip **cannot capture room sound from a playback-only laptop speaker**. The speaker would need a physical return path and a documented recording interface. For example, [TI TAS2781](https://www.ti.com/lit/ds/symlink/tas2781.pdf) measures speaker voltage and current for protection. This capability alone does not provide a Windows audio input. CoilFlip installs no kernel driver or firmware.

## Reduce playback in a Line In recording

This window inherits your current post-recording gain. Its preview volume is capped at 25%. The separate Music test caps the reference at 50% and plays back the recording at a lower level.

To hear what remains after reducing the sound sent to your headphones, use **Speaker → Reduce playback**. This experiment needs two simultaneous paths. A physical Line In supplies the recording. [Windows loopback](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) supplies a mono reference from **all apps playing on the selected output**. An output alone supplies no room signal. Switching a jack between roles does not establish simultaneous support.

1. Connect a passive pickup to Line In. Select that input and the output playing your own test audio. For example, use the blue Line In and the green playback output on a PC that supports both. Close unrelated audio apps.
2. Open **Reduce playback** and check both device names. Select 2 to 60 seconds. Play your own audio on that output and click **Start recording**. Esc or minimizing cancels the take.
3. After capture stops, CoilFlip estimates up to two playback delays, then reduces frequency components that track playback. Choose **Play** to preview the result or **Save WAV** to keep it. The reference stays in memory. This mode does not stream or run indefinitely.

![Reduce playback with separate example input and output devices](docs/reduce.png)

A reliable match is required for export. Some playback can remain, especially with reflections, distortion, changing delay or stereo cancellation. Overlapping sounds can also become quieter. The reported level change compares total signal energy before and after processing. It does not measure separation quality.

### Try the filter without recording

Run this from the extracted folder in PowerShell. It processes the two previous test files without opening an audio device. The original 11-second recording came from a blue Line In. Both originals stay unchanged.

```powershell
.\coilflip-cli.exe reduce-files --line samples\line-in.wav --reference samples\reference.wav --out reduced.wav
```

In the bundled example, the filter identified two delays of about 1.16 and 2.35 seconds. The note detector matched 13 of 16 notes in the original Line In recording and 2 of 16 after filtering. The overall level fell by 4.3 dB. The test measures how much of this melody remains detectable. It cannot establish how well a different sound was preserved.

For your own offline tests, use two local 48 kHz, 16-bit mono PCM WAV files, each 2 to 60 seconds long and up to 8 MiB. Use a new output filename. The resulting WAV has the same duration as the Line In file.

## Save a WAV

**Playback volume** controls listening in the app. **Post-recording gain** affects playback and WAV export of a Line In take. The gain stage limits peaks and leaves the original take intact. For an unprocessed copy, select the entire recording, set gain to **0 dB** and turn noise reduction **Off**.

Choose **Start recording** for a Line In take of up to 60 seconds. Click **Stop** or press Esc to finish. Adjust **Post-recording gain** for playback and export. The **Noise reduction** slider adjusts local processing. Choose **Save WAV** to export the selection.

For long sessions, enable **Unlimited recording**, click **Record to WAV** and choose a new file. Audio goes straight to disk as unfiltered 48 kHz, mono, 16-bit PCM. Allow about 346 MB per hour. A new numbered file starts every six hours until you stop or storage runs out. This mode continues when minimized. Stop before disconnecting the input or shutting down.

## Command line

Run `coilflip-cli.exe jacks --green` for a silent green input check. Exit code 0 means one green Line In passed the connection and format checks. Code 3 means no qualifying input was available. This check cannot verify the signal itself. The local commands `test`, `compare`, `music`, `reduce` and `record` accept `--input green` in place of a device ID. If the check fails, they stop without selecting a different input. Streaming still requires a specific ID.

**Windows analog inputs.** Use `list` or `jacks` to find a Windows analog input ID. Pass it to a local command with `--input`. For external mic, headset mic, speaker feed or headphone feed, check the device name and type `YES` in an interactive terminal. The CLI cannot switch Realtek pins. Both `--input green` and streaming require verified Line In devices.

Run these PowerShell commands individually from the extracted directory. Use `jacks` to inspect the ports without opening an audio stream. Use `list` for compatible devices and playback IDs. Recording, test, reduction and music default to `--channel auto`. To lock the channel use `--channel left`, `--channel right` or a one-based number such as `--channel 3`. Stop with Ctrl+C.

```powershell
.\coilflip-cli.exe jacks
.\coilflip-cli.exe list
$line = Read-Host 'Line In ID'
$outID = Read-Host 'Playback ID'
.\coilflip-cli.exe test --input $line
.\coilflip-cli.exe compare --input $line   # Optional, requires at least two channels
.\coilflip-cli.exe music --input $line --output $outID
.\coilflip-cli.exe reduce --input $line --output $outID --seconds 10 --out cleaned.wav   # Type YES to start
.\coilflip-cli.exe record --input $line --seconds 20 --out check.wav
.\coilflip-cli.exe record --input $line --unlimited --out session.wav
```

## Optional streaming

Streaming always uses a fixed channel. In the desktop app, choose one channel before opening **Live stream**. The CLI defaults to channel 1 for streaming. Check the channel and destination before confirming.

Only streaming requires a separate [FFmpeg](https://ffmpeg.org/download.html) installation on PATH with AAC and the selected [protocol](https://ffmpeg.org/ffmpeg-protocols.html). Select the input and channel, choose **Live stream**, enter the full address and confirm the destination. Minimize or close the streaming window to stop. No destination is configured by default.

![Live stream settings for a private receiver](docs/streaming.png)

| Protocol | Destination | Transport |
| --- | --- | --- |
| SRT | `srt://host:port` | Caller mode, MPEG-TS. Set a separate passphrase for encryption. |
| RTMPS | `rtmps://host/app/key` | FLV over TLS |
| RTMP | `rtmp://host/app/key` | Unencrypted FLV |

For PowerShell 7, use a masked prompt. Type `YES` in the interactive terminal only after checking the destination. For encrypted SRT, supply the passphrase through a separate masked environment variable and use `--secret-env` with its name. SRT passphrases accept 10–64 ASCII letters, digits or `-_.~`. The CLI accepts `--gain 0` through `--gain 60` for recording, playback reduction and streaming.

```powershell
$env:COIL_DEST = Read-Host 'Full destination URL' -MaskInput
try {
    .\coilflip-cli.exe stream --input $line --channel right --url-env COIL_DEST --seconds 20
} finally {
    Remove-Item Env:COIL_DEST
}
```

Audio stays local unless you start streaming. The receiver can retain audio. Users who can inspect FFmpeg’s command line may see the URL, key or passphrase. Plain RTMP and SRT without a passphrase transmit unencrypted audio. Local tests decoded RTMP, SRT and encrypted SRT. An untrusted RTMPS certificate was rejected. A trusted remote RTMPS receiver was not tested. A short SRT test lost about 0.35 seconds at shutdown. Leave a short silence before stopping.

## Simulated audio devices

[Download the Preview 5 simulation results (CSV)](https://github.com/memues/CoilFlip/releases/download/v1.7.0-preview.5/CoilFlip-v1.7.0-preview.5-simulation.csv). Each row shows a synthetic case, the expected result and the actual result.

The [test suite](#build-from-source) runs offline with synthetic Windows endpoints, simulated HD Audio registers and generated audio buffers. It never opens a microphone, a playback device or a physical driver stream in simulation mode. A pass means the observed outcome matched the expectation. For example, an output-only socket should be rejected.

| What the simulator checks | Checks | What the result means |
| --- | ---: | --- |
| Startup and input choice | 1,152 | 432 starting configurations and 720 checks that an explicit choice survives refresh. |
| Windows device descriptions | 19,278 | Tests role, connector, language, bus and state. A digital label or optical or digital connector must not be accepted as analog Line In. |
| Realtek routing | 6,156 | 38 simulated topologies with direct, mixer and selector routes. Includes busy devices, changing pins and invalid streams. |
| Audio formats | 1,746 | Compares converted signals from 492 source formats with mathematical references and rejects 18 invalid inputs. |

A separate parser test checks all 65,536 possible four-digit Realtek device IDs. It checks syntax only. These values do not represent 65,536 cards. The simulations cannot verify board wiring, a manufacturer's driver implementation, jack sensors or physical sound pickup on an untested PC.

## Build from source

Use Windows x64 with the .NET 10 SDK. From the repository root, run the following in PowerShell. The default tests use fixtures and the two published WAVs. They do not start a live recording.

```powershell
dotnet restore --locked-mode
dotnet build -c Release --no-restore -warnaserror
dotnet run --project tests -c Release --no-build
dotnet run --project desktop-tests -c Release --no-build
# Omit the CSV path for console output only, or supply a new file name.
dotnet run --project desktop-tests -c Release --no-build -- --simulate-audio audio-checks.csv
dotnet publish src/App/App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o artifacts
dotnet publish src/Cli/Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o cli-artifacts
```

The desktop executable is `artifacts/CoilFlip.exe` and the command-line executable is `cli-artifacts/coilflip-cli.exe`. Local builds are unsigned. Both use the library in `src/Core`. The optional vibration sensor firmware and FFmpeg are separate from the Windows source and build.

**Removal.** Stop recording or streaming, close CoilFlip and delete the extracted folder. Exported recordings are separate. If a jack stayed in input mode, restore its playback role in the audio driver controls. Unplugging and reconnecting or restarting the PC may also restore it.

[MIT License](LICENSE) · [Third-party notices](THIRD_PARTY.txt) · [Support the project on Patreon](https://www.patreon.com/gargamelus)
