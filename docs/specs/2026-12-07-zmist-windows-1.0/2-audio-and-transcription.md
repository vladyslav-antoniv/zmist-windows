# 2. Audio and transcription

> §2.1 and §2.2 are **Windows**. §2.3 and §2.4 are **same as Zmist for Mac**
> (Mac 1.0 spec, `2-audio-and-transcription.md`), word for word.

```
 microphone: default recording device (WASAPI, shared)          ── 16 kHz mono ──┐
                                                                                 ├─ SpeechProvider ─ utterances ─ database ─ chat
 call audio: loopback of the default playback device (WASAPI)  ── 16 kHz mono ──┘
```

## 2.1 Capture — Windows

- **Microphone** — the default recording device (the one Windows Sound
  settings call "default", console role), opened through WASAPI in shared
  mode. This channel is "me". No audio effects are asked for: like the Mac
  with voice processing off (`Budgets.microphoneVoiceProcessing`), Zmist does
  not request echo cancellation. Whatever format the device gives is turned
  into 16 kHz mono 16-bit samples (`Budgets.audioSampleRate`).
- **Call audio** — WASAPI loopback of the default playback device in shared
  mode: what the computer plays on that device, from any app. This channel is
  "them". The user never picks a meeting app. A call opened after «Start» is
  heard, because loopback does not depend on which apps run.
- **Both channels** go through the same voice-activity gate as on the Mac
  (§2.3 «Silence is not sent»). Loopback delivers no data while nothing plays;
  that is silence, not an error. The debug log counts chunks and the level of
  each channel, never the sound or the words.
- **Loudspeakers.** Without echo cancellation the microphone hears the other
  side. The form factor of the playback device (`PKEY_AudioEndpoint_FormFactor`)
  decides: *Speakers* and *Digital audio display device* (HDMI, DisplayPort)
  are loudspeakers; everything else (headphones, headset, handset, line
  level, S/PDIF, unknown) is taken for headphones. On loudspeakers,
  microphone audio is replaced with silence while the call-audio channel has
  a voice and for `Budgets.loudspeakerEchoTail` after. With headphones
  nothing is muted.
- **A device change mid-call** (`IMMNotificationClient`, default device
  changed or removed) restarts the source of that channel on the new default
  device, in its format. If it cannot start, it is tried once more after
  `Budgets.microphoneRestartRetryDelay` (1 s); then the chat shows one banner,
  "The microphone stopped. Press Stop and start again." or "The call audio
  stopped. Press Stop and start again." The recording goes on with the other
  channel. When the call-audio source moves to a new playback device,
  "loudspeakers or headphones" is decided again for that device.
- Known costs:
  - Every sound the playback device plays is transcribed as "them": music, a
    video in another tab, notification sounds, also those that started before
    «Start».
  - On loudspeakers, any such sound also mutes the microphone, and words the
    user says over the other side are lost.
  - A call app set to play on a device that is *not* the default playback
    device is not heard. The user is told to use the default device.
  - A loudspeaker whose driver reports another form factor (some Bluetooth
    and USB speakers) is taken for headphones: the other side's voice from
    it is written down as the user's.
- **Differs from the Mac.**
  - *Sound that plays at «Start» is heard.* The Mac excludes the processes
    that run at «Start» and are not call apps (music, system sounds); device
    loopback on Windows cannot exclude a process. Per-process loopback can,
    but needs Windows 10 build 20348 or later and has an open report of not
    capturing Microsoft Teams
    (`docs/decisions/2026-12-07-device-loopback.md`).
  - *The playback device is followed.* On the Mac the call-audio tap stays on
    the output device chosen at «Start» (a known limit of the Mac). On Windows
    loopback moves to the new default device, as the owner asked.

## 2.2 Permissions — Windows

- **Microphone.** Windows asks nothing of a desktop app; access is a switch
  in Settings › Privacy & security › Microphone («Microphone access» and «Let
  desktop apps access your microphone»). Zmist learns whether access is
  allowed by opening the microphone: a refusal (`E_ACCESSDENIED`) means the
  switch is off. First launch checks it and does not let the user past
  onboarding without it: the first call would be empty. Screen 2 «Permission
  missing» opens that Settings page (`ms-settings:privacy-microphone`).
- **Call audio** needs no permission on Windows.
- **Screenshots** need no permission on Windows (§6.5).
- The microphone is re-checked before every recording.
- **Differs from the Mac.** There is no "system audio recording" or "screen
  recording" permission to ask for, so onboarding has one permission instead
  of two, and none is asked at the first screenshot.

## 2.3 Soniox

- Model `stt-rt-v6` over WebSocket, one stream per channel.
- **Context.** Names and terms from the space (file titles, headings, the
  description) are sent as Soniox context so that rare words are spelled right.
- **Silence is not sent.** A local voice-activity gate drops silence; a ping
  every 5 s holds the connection (Soniox closes an idle stream after 20 s) and
  proves it is alive.
- **Billing.** Soniox bills a stream for the whole time it is open, not for
  the audio sent: "You are charged for the full stream duration, not just the
  audio processed." (docs.soniox.com, «Connection keepalive»,
  `https://soniox.com/docs/stt/rt/connection-keepalive`, read 2026-12-01).
  Both streams are open for the whole call, so a call costs about 2 × its
  length at the hourly price (§7.1). Not sending silence saves bandwidth, not
  money. The one lever left is closing a stream during a long silence:
  `docs/decisions/2026-12-01-soniox-idle-streams.md`, not built.
- **Reconnect.** Up to 60 s of audio is kept in memory and resent after a
  drop. An unfinished utterance is completed, not duplicated.
- **Long calls.** A stream lasts at most 300 minutes; Zmist opens a new one
  before that, unnoticed.
- **«Stop».** Each stream gets the empty end frame and waits for its last
  words at most `Budgets.sonioxFinishTimeout` (5 s), also when sending that
  frame finds the connection gone. A «Stop» pressed while «Start» is still
  opening the streams waits for the start, then stops; a stream or a source
  that opens after «Stop» is closed at once.
- Everything Soniox-specific sits behind `SpeechProvider`, so the service can
  be replaced.

## 2.4 Utterances

- Final tokens become utterances; neighbors from the same channel within a
  short gap are merged.
- Each utterance is written to the database as it is finalized.
- Every ~10 minutes Haiku refreshes a rolling summary of the earlier part of
  the conversation in the background (§4.6).
