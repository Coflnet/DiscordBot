using SkiaSharp;

namespace Coflnet.DiscordBot.ScreenshotSearch;

/// <summary>An unpacked image, three bytes per pixel</summary>
internal sealed record Pixels(byte[] Data, int Width, int Height)
{
    private const int MaxPixels = 16_000_000;

    internal Rgb this[int x, int y]
    {
        get
        {
            var i = (y * Width + x) * 3;
            return new(Data[i], Data[i + 1], Data[i + 2]);
        }
    }

    /// <returns>null if the data is no image or too large</returns>
    internal static Pixels? Load(byte[] data)
    {
        // the header is checked first, a tiny file can unpack to gigabytes
        using var stream = new SKMemoryStream(data);
        using var codec = SKCodec.Create(stream);
        if (codec == null || (long)codec.Info.Width * codec.Info.Height > MaxPixels)
            return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        // the rest of a broken image is black
        if (codec.GetPixels(info, out var rgba) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            return null;
        var pixels = new byte[info.Width * info.Height * 3];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = rgba[i / 3 * 4 + i % 3];
        return new(pixels, info.Width, info.Height);
    }
}
