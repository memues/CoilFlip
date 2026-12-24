# CoilFlip privacy

The desktop app and CLI do not require an account. CoilFlip has no analytics or automatic audio uploads. It transfers data over the network only when you explicitly request it.

## On your computer

- Jack check reads local device and connector information. Selecting a device or starting the app does not start recording.
- When you start a test or recording, CoilFlip can capture audio from a physical line input or a compatible analog jack. The desktop app can switch a supported output to input. The jack may stay in input mode after Stop or exit. A driver reset, restart or reconnection may restore playback.
- Audio output and Reduce playback can include sound from other applications on the selected output. The optional sensor and fan tools read local device data when requested.
- A take may use a temporary file set to delete on close. Saved WAV and CSV files remain where you save them. Unlimited recording writes directly to disk and can continue while minimized. Stop it before leaving the computer.

## Network features

Streaming is optional. When you start a stream, CoilFlip passes audio and the destination to a separately installed FFmpeg process. The receiver can retain audio. Other users with permission to inspect process arguments may see stream addresses or credentials. Plain RTMP is unencrypted. Review the privacy policy of your streaming provider before connecting.

The Patreon button opens a page in your browser on request. Downloads and project support pages use the [GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement) and [Patreon](https://www.patreon.com/policy/privacy) privacy policies. CoilFlip does not send recordings to either service or to the code signing provider.

Avoid sharing recordings or logs containing private conversations, device identifiers or stream credentials in public issues.
