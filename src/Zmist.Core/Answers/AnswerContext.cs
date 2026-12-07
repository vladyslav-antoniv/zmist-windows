using Zmist.Core.Claude;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Answers;

/// <summary>Everything about the space and its materials an answer may use.</summary>
/// <param name="PageMaps">[3] page lines of every file's map.</param>
/// <param name="ReadsInFull">[4] the text of «reads in full» files, with counted weights.</param>
/// <param name="ConversationMaterials">[5] materials of this conversation.</param>
/// <param name="SectionMaps">Section lines of the files involved, for the detailed model.</param>
public sealed record AnswerContext(
    Space Space, IReadOnlyList<ContentBlock> PageMaps, IReadOnlyList<ContentBlock> ReadsInFull,
    IReadOnlyList<ContentBlock> ConversationMaterials, IReadOnlyList<string> SectionMaps)
{
    public AnswerContext(Space space) : this(space, [], [], [], [])
    {
    }
}

/// <summary>An image, JPEG-encoded, with its size in pixels.</summary>
public sealed record EncodedImage(byte[] Jpeg, int PixelWidth, int PixelHeight)
{
    public bool Equals(EncodedImage? other) => other is not null && PixelWidth == other.PixelWidth && PixelHeight == other.PixelHeight && Jpeg.AsSpan().SequenceEqual(other.Jpeg);

    public override int GetHashCode() => HashCode.Combine(PixelWidth, PixelHeight, Jpeg.Length);

    public ContentBlock.Image Block => new(Jpeg, PixelWidth, PixelHeight);
}
