using Glimpse.Core.Running;
using Glimpse.Synthetic;

namespace Glimpse.Adapters.Tests;

internal static class Scenes
{
    public const int FrameWidth = 320;
    public const int FrameHeight = 240;
    public const int TemplateWidth = 40;
    public const int TemplateHeight = 30;
    public const ulong TemplateSeed = 7;

    public static BgrImage Template() => SyntheticImages.Pattern(TemplateSeed, TemplateWidth, TemplateHeight);

    public static byte[] TemplatePng() => PngBuilder.EncodeRgb(Template());

    /// <summary>A background with the given images pasted in.</summary>
    public static BgrImage Scene(params (BgrImage Image, int X, int Y)[] items)
    {
        BgrImage scene = SyntheticImages.Background(99, FrameWidth, FrameHeight);
        foreach (var (image, x, y) in items)
        {
            scene.Paste(image, x, y);
        }

        return scene;
    }

    public static Frame Bgr(BgrImage image) => Frame.CreatePacked(image.Width, image.Height, FramePixelFormat.Bgr24, image.Pixels);

    public static Frame Rgb(BgrImage image)
    {
        var rgb = new byte[image.Pixels.Length];
        for (int i = 0; i < rgb.Length; i += 3)
        {
            rgb[i] = image.Pixels[i + 2];
            rgb[i + 1] = image.Pixels[i + 1];
            rgb[i + 2] = image.Pixels[i];
        }

        return Frame.CreatePacked(image.Width, image.Height, FramePixelFormat.Rgb24, rgb);
    }

    public static Frame Bgra(BgrImage image, byte alpha = 255, bool rgba = false)
    {
        var data = new byte[image.Width * image.Height * 4];
        for (int i = 0; i < image.Width * image.Height; i++)
        {
            data[i * 4] = image.Pixels[i * 3 + (rgba ? 2 : 0)];
            data[i * 4 + 1] = image.Pixels[i * 3 + 1];
            data[i * 4 + 2] = image.Pixels[i * 3 + (rgba ? 0 : 2)];
            data[i * 4 + 3] = alpha;
        }

        return Frame.CreatePacked(image.Width, image.Height, rgba ? FramePixelFormat.Rgba32 : FramePixelFormat.Bgra32, data);
    }

    /// <summary>A frame whose rows are padded; the padding bytes hold junk.</summary>
    public static Frame PaddedBgr(BgrImage image, int padding)
    {
        int stride = image.Width * 3 + padding;
        var data = new byte[stride * (image.Height - 1) + image.Width * 3];
        Array.Fill(data, (byte)0xAB);
        for (int y = 0; y < image.Height; y++)
        {
            Buffer.BlockCopy(image.Pixels, y * image.Width * 3, data, y * stride, image.Width * 3);
        }

        return new Frame(image.Width, image.Height, FramePixelFormat.Bgr24, stride, data);
    }

    public static Frame Gray(BgrImage image)
    {
        var gray = new byte[image.Width * image.Height];
        for (int i = 0; i < gray.Length; i++)
        {
            gray[i] = (byte)((image.Pixels[i * 3] * 114 + image.Pixels[i * 3 + 1] * 587 + image.Pixels[i * 3 + 2] * 299) / 1000);
        }

        return Frame.CreatePacked(image.Width, image.Height, FramePixelFormat.Gray8, gray);
    }
}
