# CoilFlip privacy

The desktop app and CLI do not require an account. CoilFlip has no analytics or automatic audio uploads. It transfers data over the network only when you explicitly request it.

## On your computer

- Jack check reads local device and connector information. Selecting a device or starting the app does not start recording.
- During the desktop **5 s test** in **Auto**, CoilFlip compares the first two input channels in memory if both are available. It clears the comparison buffers after the test and keeps one mono take for review. Saving a WAV requires a separate action.
- If no detected external jack or verified line input is available at startup, Preview 5 can preselect a single compatible green Realtek jack already in **Input mode**. **Check connection** means the sensor cannot confirm the plug. You can change the selection. Every 5-second test or local recording of up to 60 seconds on that jack requires explicit confirmation. It may pick up nearby sounds. The jack stays in input mode after Stop. Stop manually before unplugging.
- Since 1.7.0-preview.1, **Speaker** also offers compatible Windows analog inputs. External microphone and headset jacks, speaker feeds and headphone feeds require manual selection. These feeds can include PC playback. The CLI asks for an interactive `YES` before using a microphone or feed. CoilFlip never falls back to the system microphone.
- Starting a recording or test can switch a supported external Realtek output to input. It stays in input mode after Stop or exit. A driver reset, restart or reconnection may restore playback. Stop manually before unplugging a jack marked **Plug unknown**.
- The experimental **Built-in speaker** mode requires confirmation for each 5-second test or local recording of up to 60 seconds. It may pick up nearby sounds. CoilFlip attempts to restore playback after capture or failed startup unless the route changed.
- Audio output and Reduce playback can include sound from other applications on the selected output. The optional sensor and fan tools read local device data when requested.
- A take may use a temporary file set to delete on close. Saved WAV and CSV files remain where you save them. Unlimited recording writes directly to disk and can continue while minimized. Stop it before leaving the computer.

## Network features

Streaming is optional and restricted to verified Windows Line In devices. All additional preview inputs and direct Realtek routes are local only. When you start a stream, CoilFlip passes audio and the destination to a separately installed FFmpeg process. The receiver can retain audio. Other users with permission to inspect process arguments may see stream addresses or credentials. Plain RTMP is unencrypted. Review the privacy policy of your streaming provider before connecting.

The Patreon button opens a page in your browser on request. Downloads and project support pages use the [GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement) and [Patreon](https://www.patreon.com/policy/privacy) privacy policies. CoilFlip does not send recordings to either service or to the code signing provider.

Avoid sharing recordings or logs containing private conversations, device identifiers or stream credentials in public issues.
