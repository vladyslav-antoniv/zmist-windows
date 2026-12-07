# Stage 2 contract — Core: storage, costs, transcription

Ports the Mac modules `Storage`, `Costs`, `Settings`, `Keys` (the vault
interface), `Diagnostics`, `Transcription` and `Transcript` (without the view
models, which come with the app), and the pure parts of `AudioCapture`.

```
 IAudioSource(me) ─┐                                       ┌─ SpeechEvent ─ UtteranceAssembler ─ TranscriptRecorder ─ database (at once)
                   ├─ VoiceActivityGate ─ ISpeechStream ───┤
 IAudioSource(them)┘   (drops silence)    (Soniox, C#)     └─ live line ─ chat (stage 6)
```

## Types (in the code)

| Mac | C# | Notes |
|-----|----|-------|
| `AppDatabase` (GRDB queue) | `Storage/AppDatabase` | one connection, one caller at a time, a transaction per write |
| `Schema` | `Storage/Schema` | the Mac's migrations and SQL; `chunk_vectors` is a plain table |
| records | `Storage/Records/*`, `Storage/RecordRows` | dates stored as GRDB writes them, UTC to the millisecond |
| `Money`, `Pricing`, `Budgets`, `DailyLimit`, `CostLedger`, `UsageRecorder` | `Costs/*` | same numbers, checked against `tests/Golden/mac` |
| `AppSettings`, `SettingsStore` | `Settings/*` | a JSON file instead of `UserDefaults`, same keys |
| `KeyVault`, `SecretKind` | `Keys/KeyVault` | Credential Manager arrives in stage 5 |
| `DebugLog` | `Diagnostics/DebugLog` | no conversation text, no file names, no keys |
| `AudioChunk`, `AudioSource`, `VoiceActivityGate` | `AudioCapture/*` | the Windows sources arrive in stage 5 |
| `SpeechProvider`, `SonioxSession`, `SonioxSpeechProvider`, `ScriptedSpeechProvider` | `Transcription/*` | `ClientWebSocket` behind `IWebSocketConnector` |
| `UtteranceAssembler`, `TranscriptRecorder`, `RollingSummarizer`, `EchoDetector`, `RecordingSession` | `Transcript/*` | actors become `SerialExecutor` |
| `JSONEncoder` behavior | `Json/SwiftJsonWriter` | byte-compatible with the Mac |

## Tests

Ported one to one from the Mac where the logic is the same; the bug each
catches is in its name.

| Group | Tests |
|-------|-------|
| Soniox session | key in header, drop mid-utterance → reconnect and resend once, refused reconnect → new stream with unfinished audio, 401/402 fail without retry, `connection_replaced` ignored, missing pong → lost, billed for the whole open time, finish waits for `finished`, finish gives up after the timeout (also when its frame finds the connection gone), a stream that connects after the close is shut |
| Soniox messages, buffer, timeline, stream | start request fields, context trimming, controls, parsing every server message, unknown message is an error; buffer numbering, confirmation, 60-second cap, cut at the exact sample, PCM byte order; timeline across gaps; missing key, refused connection, rollover at a pause |
| Gate | silence, pre-roll, click dropped, hangover once, short pause, frames across chunks |
| Transcript | provisional never stored, merge within the gap, no merge across the other side, close all; a crash loses only the open utterance; merge updates the row; a failed write is reported and the next one still happens; summary schedule and storage; echo |
| Recording session | a scripted call lands in the database and the chat; a channel that cannot start is a problem; no channel → error; microphone or call audio giving up is a banner; stop is not a give-up; a closed stream is billed; a source that cannot start closes its billed stream; loudspeakers mute the microphone, headphones do not; stop while starting |
| Storage, costs, settings, spaces, keys, log | round trip of every table, cascades, constraints, trigram search, reopening; pricing; daily limit; ledger; settings old and malformed; space rules; masking; log trimming |
| Golden | schema object by object and migration names; every rate, price, rounding and formatted amount; every budget; Soniox messages by content; encoder byte for byte |

The Mac's `vectorSearchReturnsTheNearestChunk` moves to stage 4 with the
search code.

## Done when

All Core tests green on macOS and Windows CI; each new kind of test checked by
breaking the code.
