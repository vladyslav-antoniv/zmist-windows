namespace Zmist.Core.Transcription;

public static class SonioxEndpoints
{
    public static readonly Uri Models = new("https://api.soniox.com/v1/models");
    public static readonly Uri Realtime = new("wss://stt-rt.soniox.com/transcribe-websocket");
    public const string RealtimeModel = "stt-rt-v6";
}
