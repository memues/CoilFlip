# CoilFlip

**Can a pair of wired headphones pick up a melody?** CoilFlip plays an eight-second tune, records the tiny voltage from a passive speaker coil through your PC’s Line In, then plays back what the coil picked up. Compare the two and see how many of the 16 notes match.

[Download for Windows x64](https://github.com/memues/CoilFlip/releases/latest) · [Compare the audio samples](#compare-the-melody-and-the-recording) · [Patreon](https://www.patreon.com/gargamelus)

## Terms of Use

**You may use CoilFlip only for your own individual experiments in a test environment you control. You may test only on yourself. Do not use CoilFlip to test or monitor anyone else.**

Do not record or stream anyone else, even with their permission. Keep test streams private and use only receivers you control. [Read the full Terms of Use](TERMS.md).

![CoilFlip showing the synthetic test melody](docs/sample.png)

## Compare the melody and the recording

| WAV file | Duration | What you hear |
| --- | ---: | --- |
| [Test melody](https://github.com/memues/CoilFlip/releases/download/v1.2.0/reference.wav) | 8 s | The 16 notes played through a TV speaker. |
| [Headphone recording](https://github.com/memues/CoilFlip/releases/download/v1.2.0/line-in.wav) | 11 s | The right earpiece of a passive pair of headphones connected to a physical Line In. The melody starts around 2.36 s. |

Start at low volume. In this close-range test, CoilFlip matched **13 of 16 notes**. You can hear background noise in the recording. The recording was processed with a 30 Hz high-pass filter and up to 60 dB of gain, with peaks capped at 80% of full scale. No reference audio was mixed in. Both WAVs are mono, 48 kHz, 16-bit PCM.

[Browse both WAV files on GitHub](https://github.com/memues/CoilFlip/tree/main/samples)

## Try it in five steps

1. Download the Windows x64 ZIP under **Assets** and extract it. Open `CoilFlip.exe`. The desktop app and CLI are in English. Both include the .NET runtime and are unsigned. The ZIP also includes both WAV files in the `samples` folder. You can check the ZIP with `Get-FileHash` in PowerShell and compare it with `SHA256SUMS.txt`.
2. To try the waveform without recording, choose **Open sample**, then **Play**. Drag across the waveform to select a segment. Double-click to select all.
3. For a physical test, plug the speaker lead of a passive pair of dynamic headphones into **Line In**, usually light blue. Disconnect any detachable mic. Use only a compatible passive driver isolated from amplifiers. Never connect an amplifier’s speaker output. Powered speakers, Bluetooth and USB headphones do not work as passive pickups.
4. In **Speaker**, refresh the list and select the physical line input. Select **Right** or **Left**. Use **Compare channels** to find the more sensitive earpiece. For the **5 s test**, stay quiet for two seconds, then hum softly near the driver for three seconds.
5. Place that earpiece a few centimetres from a separate speaker. Choose the speaker under **Playback device**, start at low volume and open **Music test**. The app records for about 11 seconds, stops input, then plays the amplified capture without adding the reference tune. Closing the test window discards the take.

<details>
<summary>View the speaker and test windows</summary>

![Speaker settings and jack guide](docs/line.png)

![Compare channels before recording](docs/channels.png)

![Play the melody and hear the Line In recording](docs/music.png)

</details>

## Which jack works?

A [moving coil](https://www.mouser.com/pdfDocs/ChoosingTheRightMicrophone-2.pdf) can generate a small voltage when sound moves its diaphragm. The earpiece itself acts as the acoustic sensor. Device names come from Windows and may appear in your system language. CoilFlip opens a verified physical Line In endpoint. It does not open the PC’s microphone or use mouse data.

A green jack usually carries audio **out**. It works for physical capture only if your hardware and driver can reassign that exact jack to **Line In** and Windows reports an active physical line input. Check the manufacturer’s audio control panel, then refresh CoilFlip. Renaming a playback device will not change its direction. **Jack guide** explains the two cases. On some surround configurations you need stereo mode to free the blue input.

If the jack stays an output, **Audio output** uses [Windows loopback](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) to record the digital mix sent to a playback device for up to 15 minutes. This can include other applications. It cannot measure the room. **Vibration** is a separate, optional hardware mode for a compatible external sensor board. The board and firmware are outside this package.

Results vary with coil sensitivity, input electronics, room noise and distance. A note match tells you the signal contained energy near that note. It cannot prove the acoustic path or establish speech intelligibility. Gain also raises noise.

## Save a WAV

Choose **Start recording** for a Line In take of up to 60 seconds. Click **Stop** or press Esc to finish. Adjust **Post-recording gain** for playback and export. The **Noise reduction** slider adjusts local processing. Choose **Save WAV** to export the selection.

For long sessions, enable **Unlimited recording**, click **Record to WAV** and choose a new file. Audio goes straight to disk as unfiltered 48 kHz, mono, 16-bit PCM. Allow about 346 MB per hour. A new numbered file starts every six hours until you stop or storage runs out. This mode continues when minimized. Stop before disconnecting the input or shutting down.

## Command line

Run these PowerShell commands individually from the extracted directory. Use the IDs from `list`. The CLI defaults to left. Use left for mono devices. Stop with Ctrl+C.

```powershell
.\coilflip-cli.exe list
$line = Read-Host 'Line In ID'
$outID = Read-Host 'Playback ID'
.\coilflip-cli.exe test --input $line --channel right
.\coilflip-cli.exe music --input $line --channel right --output $outID
.\coilflip-cli.exe record --input $line --channel right --seconds 20 --out check.wav
.\coilflip-cli.exe record --input $line --channel right --unlimited --out session.wav
```

## Optional streaming

Only streaming requires a separate [FFmpeg](https://ffmpeg.org/download.html) installation on PATH with AAC and the selected [protocol](https://ffmpeg.org/ffmpeg-protocols.html). Select the input and channel, choose **Live stream**, enter the full address and confirm the destination. Minimize or close the streaming window to stop. No destination is configured by default.

![Live stream settings for a private receiver](docs/streaming.png)

| Protocol | Destination | Transport |
| --- | --- | --- |
| SRT | `srt://host:port` | Caller mode, MPEG-TS. Set a separate passphrase for encryption. |
| RTMPS | `rtmps://host/app/key` | FLV over TLS |
| RTMP | `rtmp://host/app/key` | Unencrypted FLV |

For PowerShell 7, use a masked prompt. Type `YES` in the interactive terminal only after checking the destination. For encrypted SRT, supply the passphrase through a separate masked environment variable and use `--secret-env` with its name. SRT passphrases accept 10–64 ASCII letters, digits or `-_.~`. The CLI accepts `--gain 0` through `--gain 60` for recording and streaming.

```powershell
$env:COIL_DEST = Read-Host 'Full destination URL' -MaskInput
try {
    .\coilflip-cli.exe stream --input $line --channel right --url-env COIL_DEST --seconds 20
} finally {
    Remove-Item Env:COIL_DEST
}
```

Audio stays local unless you start streaming. The receiver can retain audio. Users who can inspect FFmpeg’s command line may see the URL, key or passphrase. Plain RTMP and SRT without a passphrase transmit unencrypted audio. Local tests decoded RTMP, SRT and encrypted SRT. An untrusted RTMPS certificate was rejected. A trusted remote RTMPS receiver was not tested. A short SRT test lost about 0.35 seconds at shutdown. Leave a short silence before stopping.

[Third-party notices](THIRD_PARTY.txt) · [Support the project on Patreon](https://www.patreon.com/gargamelus)
