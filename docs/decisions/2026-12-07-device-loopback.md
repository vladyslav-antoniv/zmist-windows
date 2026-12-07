# Call audio: loopback of the default playback device

Owner's decision (2026-12-07), recorded here with the evidence.

**Chosen:** WASAPI loopback of the default playback device in shared mode
(Windows 1.0 spec §2.1 «Capture»).

| Option | For | Against |
|--------|-----|---------|
| Device loopback (chosen) | Works on every Windows 10 and 11 build; hears any call app, including Teams; documented and stable since Windows Vista (learn.microsoft.com, «Loopback Recording») | Hears every sound on that device, also sound that started before «Start» (music, notifications) |
| Process loopback (`AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK`) | Can include or exclude a process tree, like the Mac tap | Needs Windows 10 build 20348 or later (the `AUDIOCLIENT_ACTIVATION_PARAMS` page); an open report says it does not capture Microsoft Teams (microsoft/Windows-classic-samples issue #414); asynchronous activation through COM is more interop to get right without a Windows machine |

The cost against the Mac is written in the spec under «Differs from the Mac»:
sound playing at «Start» is heard. Process loopback can be reconsidered after
the first real calls, behind the same audio-source interface.
