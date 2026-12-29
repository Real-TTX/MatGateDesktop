using System.Runtime.InteropServices;

namespace MatGate.Core.Business;

/// <summary>
/// A picture Matgate made smaller ("Ultra sparsam" halves each side) drawn over the whole desktop again, four bytes a pixel, rows without gaps. Bilinear: the
/// text stays readable, which it does not with the nearest pixel. Large pictures are made in bands side by side.
/// </summary>
internal static class PictureStretch
{
    private const int BandPixels = 300_000;

    public static void Draw(byte[] from, int fromWidth, int fromHeight, byte[] to, int width, int height)
    {
        if (fromWidth <= 0 || fromHeight <= 0 || width <= 0 || height <= 0 || from.Length < fromWidth * fromHeight * 4 || to.Length < width * height * 4)
        {
            return;
        }

        var columns = new (int Left, int Right, uint Share)[width];
        for (var x = 0; x < width; x++)
        {
            columns[x] = Between(x, width, fromWidth);
        }

        var bands = Math.Clamp(width * height / BandPixels, 1, Math.Clamp(Environment.ProcessorCount, 1, 4));
        if (bands == 1)
        {
            Band(0, height);
            return;
        }

        Parallel.For(0, bands, band => Band(height * band / bands, height * (band + 1) / bands));

        void Band(int first, int end)
        {
            var source = MemoryMarshal.Cast<byte, uint>(from.AsSpan());
            var target = MemoryMarshal.Cast<byte, uint>(to.AsSpan());
            // Two rows of the small picture, already as wide as the large one; most rows of the large one lie between the same two.
            var (upper, lower) = (new uint[width], new uint[width]);
            var (upperRow, lowerRow) = (-1, -1);
            for (var y = first; y < end; y++)
            {
                var (above, below, share) = Between(y, height, fromHeight);
                if (above == lowerRow)
                {
                    (upper, lower, upperRow, lowerRow) = (lower, upper, lowerRow, upperRow);
                }

                if (above != upperRow)
                {
                    Widen(source.Slice(above * fromWidth, fromWidth), upper);
                    upperRow = above;
                }

                if (below != lowerRow)
                {
                    Widen(source.Slice(below * fromWidth, fromWidth), lower);
                    lowerRow = below;
                }

                var line = target.Slice(y * width, width);
                for (var x = 0; x < line.Length; x++)
                {
                    line[x] = Mix(upper[x], lower[x], share);
                }
            }
        }

        void Widen(ReadOnlySpan<uint> row, uint[] wide)
        {
            for (var x = 0; x < wide.Length; x++)
            {
                var (left, right, share) = columns[x];
                wide[x] = Mix(row[left], row[right], share);
            }
        }
    }

    // The two pixels of the small picture around the middle of this one, and the share of the second (0..256).
    private static (int First, int Second, uint Share) Between(int at, int size, int fromSize)
    {
        var place = Math.Clamp((at + 0.5) * fromSize / size - 0.5, 0, fromSize - 1);
        var first = (int)place;
        return (first, Math.Min(first + 1, fromSize - 1), (uint)Math.Round((place - first) * 256));
    }

    // Two of the four bytes at a time.
    private static uint Mix(uint first, uint second, uint share)
    {
        var rest = 256 - share;
        var even = ((first & 0x00FF00FF) * rest + (second & 0x00FF00FF) * share) >> 8 & 0x00FF00FF;
        var odd = (first >> 8 & 0x00FF00FF) * rest + (second >> 8 & 0x00FF00FF) * share & 0xFF00FF00;
        return even | odd;
    }
}
