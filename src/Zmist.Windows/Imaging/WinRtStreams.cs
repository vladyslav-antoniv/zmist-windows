using Windows.Storage.Streams;

namespace Zmist.Windows.Imaging;

/// <summary>Bytes in and out of WinRT streams.</summary>
internal static class WinRtStreams
{
    public static async Task<InMemoryRandomAccessStream> FromBytesAsync(byte[] data)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(data);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        return stream;
    }

    public static async Task<byte[]> ToBytesAsync(IRandomAccessStream stream)
    {
        var bytes = new byte[stream.Size];
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
