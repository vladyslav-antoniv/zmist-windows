namespace Zmist.Core.Storage.Records;

/// <summary>
/// A pointer to one page: <c>f1:12</c> is page 12 of file 1. Models read and write pages in
/// this form (1.0 spec §4.2 «Page selection»).
/// </summary>
public readonly record struct PageTag(long FileId, int PageNumber) : IComparable<PageTag>
{
    public override string ToString() => $"f{FileId}:{PageNumber}";

    public int CompareTo(PageTag other)
    {
        var byFile = FileId.CompareTo(other.FileId);
        return byFile != 0 ? byFile : PageNumber.CompareTo(other.PageNumber);
    }

    public static bool operator <(PageTag left, PageTag right) => left.CompareTo(right) < 0;

    public static bool operator >(PageTag left, PageTag right) => left.CompareTo(right) > 0;

    public static bool operator <=(PageTag left, PageTag right) => left.CompareTo(right) <= 0;

    public static bool operator >=(PageTag left, PageTag right) => left.CompareTo(right) >= 0;
}
