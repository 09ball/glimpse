using Glimpse.Core.Running;

namespace Glimpse.Tests.Running;

public sealed class FrameTests
{
    [Theory]
    [InlineData(FramePixelFormat.Gray8, 1)]
    [InlineData(FramePixelFormat.Rgb24, 3)]
    [InlineData(FramePixelFormat.Bgr24, 3)]
    [InlineData(FramePixelFormat.Rgba32, 4)]
    [InlineData(FramePixelFormat.Bgra32, 4)]
    public void Packed_frame_of_every_format_is_valid(FramePixelFormat format, int bytesPerPixel)
    {
        var frame = Frame.CreatePacked(5, 4, format, new byte[5 * 4 * bytesPerPixel]);
        Assert.Equal(5 * bytesPerPixel, frame.StrideBytes);
        Assert.Equal(format, frame.Format);
    }

    [Fact]
    public void Last_row_may_omit_its_padding()
    {
        // 3x2 Bgr24, stride 12: needs 12 * 1 + 9 = 21 bytes, not 24.
        Assert.Equal(21, Frame.RequiredPayloadBytes(3, 2, FramePixelFormat.Bgr24, 12));
        _ = new Frame(3, 2, FramePixelFormat.Bgr24, 12, new byte[21]);
        Assert.Throws<ArgumentException>(() => new Frame(3, 2, FramePixelFormat.Bgr24, 12, new byte[20]));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    public void Non_positive_dimensions_are_rejected(int w, int h) =>
        Assert.Throws<ArgumentException>(() => new Frame(w, h, FramePixelFormat.Gray8, 4, new byte[64]));

    [Fact]
    public void Undefined_format_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => new Frame(1, 1, (FramePixelFormat)0, 4, new byte[4]));
        Assert.Throws<ArgumentException>(() => new Frame(1, 1, (FramePixelFormat)99, 4, new byte[4]));
    }

    [Fact]
    public void Stride_smaller_than_the_row_is_rejected() =>
        Assert.Throws<ArgumentException>(() => new Frame(4, 2, FramePixelFormat.Bgr24, 11, new byte[100]));

    [Fact]
    public void Short_payload_is_rejected() =>
        Assert.Throws<ArgumentException>(() => new Frame(4, 2, FramePixelFormat.Rgba32, 16, new byte[31]));

    [Fact]
    public void Huge_dimensions_and_stride_do_not_overflow()
    {
        // 65535 x 65535 Rgba32 with a maximal stride needs far more than an int; validation must fail, not wrap.
        Assert.Throws<ArgumentException>(() => new Frame(65535, 65535, FramePixelFormat.Rgba32, int.MaxValue, new byte[16]));
        Assert.Throws<ArgumentException>(() => new Frame(int.MaxValue, int.MaxValue, FramePixelFormat.Rgba32, int.MaxValue, new byte[16]));
        Assert.NotNull(Frame.Validate(int.MaxValue, 2, FramePixelFormat.Bgra32, int.MaxValue, 100));
        Assert.Equal((long)int.MaxValue * 4 + 12, Frame.RequiredPayloadBytes(3, 5, FramePixelFormat.Bgra32, int.MaxValue));
    }

    [Fact]
    public void Packed_helper_rejects_rows_too_large_for_an_int()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Frame.CreatePacked(int.MaxValue, 1, FramePixelFormat.Rgba32, new byte[4]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Frame.CreatePacked(0, 1, FramePixelFormat.Gray8, new byte[1]));
    }
}
