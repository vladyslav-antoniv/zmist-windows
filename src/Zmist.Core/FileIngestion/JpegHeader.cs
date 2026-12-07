namespace Zmist.Core.FileIngestion;

/// <summary>The pixel size of a JPEG, read from its frame header without decoding it.</summary>
public static class JpegHeader
{
    /// <exception cref="IngestionException">The data is not a JPEG with a frame header.</exception>
    public static (int Width, int Height) Size(byte[] data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            throw IngestionException.Unreadable("The image is not a JPEG.");
        }
        var index = 2;
        while (index + 3 < data.Length)
        {
            if (data[index] != 0xFF)
            {
                break;
            }
            var marker = data[index + 1];
            if (marker == 0xFF)
            {
                index++;
                continue;
            }
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                index += 2;
                continue;
            }
            var length = (data[index + 2] << 8) | data[index + 3];
            if (IsFrameHeader(marker) && index + 8 < data.Length)
            {
                var height = (data[index + 5] << 8) | data[index + 6];
                var width = (data[index + 7] << 8) | data[index + 8];
                return (width, height);
            }
            index += 2 + length;
        }
        throw IngestionException.Unreadable("The JPEG has no frame header.");
    }

    /// <summary>SOF0–SOF15, except DHT (C4), JPG (C8) and DAC (CC), which share the range.</summary>
    private static bool IsFrameHeader(byte marker) => marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;
}
