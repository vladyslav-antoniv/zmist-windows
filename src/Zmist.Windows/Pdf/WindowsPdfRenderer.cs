using System.Runtime.InteropServices;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Zmist.Core.Answers;
using Zmist.Core.FileIngestion;
using Zmist.Windows.Imaging;

namespace Zmist.Windows.Pdf;

/// <summary>
/// PDF pages drawn by <c>Windows.Data.Pdf</c> on white (Windows 1.0 spec §3, step 5). The last
/// document opened stays open, because the pipeline renders a file page after page.
/// </summary>
public sealed class WindowsPdfRenderer : IPdfPageRenderer
{
    private const int WrongPassword = unchecked((int)0x8007_056B);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _openPath;
    private PdfDocument? _openDocument;
    private IRandomAccessStream? _openStream;

    public async Task<byte[]> RenderGrayAsync(string pdfPath, int pageIndex, int width, int height, CancellationToken cancellationToken = default)
    {
        var bgra = await RenderBgraAsync(pdfPath, pageIndex, (uint)width, (uint)height, cancellationToken);
        var gray = new byte[width * height];
        for (var pixel = 0; pixel < gray.Length; pixel++)
        {
            var offset = pixel * 4;
            gray[pixel] = (byte)Math.Round((0.114 * bgra[offset]) + (0.587 * bgra[offset + 1]) + (0.299 * bgra[offset + 2]));
        }
        return gray;
    }

    public async Task<EncodedImage> RenderJpegAsync(string pdfPath, int pageIndex, int longSide, CancellationToken cancellationToken = default)
    {
        var (pageWidth, pageHeight) = await PageSizeAsync(pdfPath, pageIndex, cancellationToken);
        var scale = longSide / Math.Max(pageWidth, pageHeight);
        var width = (uint)Math.Max(1, Math.Round(pageWidth * scale));
        var height = (uint)Math.Max(1, Math.Round(pageHeight * scale));
        var bgra = await RenderBgraAsync(pdfPath, pageIndex, width, height, cancellationToken);
        return new EncodedImage(await WindowsImageCodec.EncodeJpegAsync(bgra, width, height), (int)width, (int)height);
    }

    private async Task<(double Width, double Height)> PageSizeAsync(string path, int pageIndex, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            using var page = PageOf(await DocumentAsync(path), pageIndex);
            return (page.Size.Width, page.Size.Height);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<byte[]> RenderBgraAsync(string path, int pageIndex, uint width, uint height, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            using var page = PageOf(await DocumentAsync(path), pageIndex);
            using var png = new InMemoryRandomAccessStream();
            var options = new PdfPageRenderOptions
            {
                DestinationWidth = width,
                DestinationHeight = height,
                BackgroundColor = new global::Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 },
            };
            await page.RenderToStreamAsync(png, options);
            var decoder = await BitmapDecoder.CreateAsync(png);
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                new BitmapTransform { ScaledWidth = width, ScaledHeight = height }, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            return pixels.DetachPixelData();
        }
        catch (COMException error)
        {
            throw IngestionException.Unreadable($"The page could not be rendered (0x{error.HResult:X8}).");
        }
        finally
        {
            _lock.Release();
        }
    }

    private static PdfPage PageOf(PdfDocument document, int pageIndex) =>
        pageIndex >= 0 && pageIndex < document.PageCount
            ? document.GetPage((uint)pageIndex)
            : throw IngestionException.Unreadable($"The PDF has no page {pageIndex + 1}.");

    /// <summary>Called under the lock.</summary>
    private async Task<PdfDocument> DocumentAsync(string path)
    {
        if (_openPath == path && _openDocument is { } open)
        {
            return open;
        }
        _openStream?.Dispose();
        (_openPath, _openDocument, _openStream) = (null, null, null);
        IRandomAccessStream stream;
        try
        {
            stream = await FileRandomAccessStream.OpenAsync(path, FileAccessMode.Read);
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or FileNotFoundException)
        {
            throw IngestionException.Unreadable($"The PDF could not be opened (0x{error.HResult:X8}).");
        }
        try
        {
            var document = await PdfDocument.LoadFromStreamAsync(stream);
            (_openPath, _openDocument, _openStream) = (path, document, stream);
            return document;
        }
        catch (Exception error) when (error is COMException or ArgumentException)
        {
            stream.Dispose();
            throw error.HResult == WrongPassword
                ? new IngestionException(IngestionFailure.PasswordProtected, "The PDF is protected with a password.")
                : IngestionException.Unreadable($"The PDF could not be read (0x{error.HResult:X8}).");
        }
    }
}
