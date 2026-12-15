using Glimpse.Adapters.Imaging;
using Glimpse.Core.Running;
using Glimpse.Synthetic;

namespace Glimpse.Adapters.Tests;

public sealed class OpenCvImageFinderTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _template;

    public OpenCvImageFinderTests()
    {
        _template = _dir.Write("template.png", Scenes.TemplatePng());
    }

    public void Dispose() => _dir.Dispose();

    private ImageTarget Target(double threshold = 0.8) => new(_template, threshold);

    private static MatchEvaluation Find(OpenCvImageFinder finder, Frame frame, ImageTarget target, CancellationToken ct = default) =>
        finder.Evaluate(frame, target, ct);

    // --- exact matches and translations ---

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 80)]
    [InlineData(280, 210)] // flush against the bottom-right corner
    [InlineData(1, 210)]
    [InlineData(37, 3)]
    public void Exact_copy_is_found_and_the_centre_is_returned(int x, int y)
    {
        using var finder = new OpenCvImageFinder();
        var scene = Scenes.Scene((Scenes.Template(), x, y));

        MatchEvaluation m = Find(finder, Scenes.Bgr(scene), Target());

        Assert.Equal(new MatchPoint(x + 20, y + 15), m.Result.Point);
        Assert.Equal(1.0, m.Scale);
        Assert.True(m.Score >= 0.999, $"score {m.Score}");
    }

    [Fact]
    public void Centre_uses_integer_division_of_the_resized_size()
    {
        // Odd template size: 41x31 pasted at (10,20): the centre is left + 41/2 = 30 and top + 31/2 = 35.
        string path = _dir.Write("odd.png", PngBuilder.EncodeRgb(SyntheticImages.Pattern(3, 41, 31)));
        using var finder = new OpenCvImageFinder(new ImageMatchingOptions { Scales = [1.0] });
        var scene = Scenes.Scene((SyntheticImages.Pattern(3, 41, 31), 10, 20));

        MatchEvaluation m = Find(finder, Scenes.Bgr(scene), new ImageTarget(path, 0.8));

        Assert.Equal(new MatchPoint(30, 35), m.Result.Point);
    }

    [Fact]
    public void Match_in_the_same_frame_object_is_repeatable()
    {
        using var finder = new OpenCvImageFinder();
        Frame frame = Scenes.Bgr(Scenes.Scene((Scenes.Template(), 150, 100)));
        MatchEvaluation a = Find(finder, frame, Target());
        MatchEvaluation b = Find(finder, frame, Target());
        Assert.Equal(a, b);
    }

    // --- scale ---

    [Theory]
    [InlineData(0.8, 32, 24)]
    [InlineData(0.9, 36, 27)]
    [InlineData(1.1, 44, 33)]
    [InlineData(1.25, 50, 38)] // 37.5 rounds away from zero
    public void Resized_copy_is_found_with_centre_error_of_at_most_one_pixel(double scale, int w, int h)
    {
        using var finder = new OpenCvImageFinder();
        const int x = 120;
        const int y = 90;
        var scene = Scenes.Scene((SyntheticImages.Pattern(Scenes.TemplateSeed, w, h), x, y));

        MatchEvaluation m = Find(finder, Scenes.Bgr(scene), Target());

        Assert.NotNull(m.Result.Point);
        Assert.Equal(scale, m.Scale);
        Assert.InRange(Math.Abs(m.Result.Point!.Value.X - (x + w / 2.0)), 0, 1);
        Assert.InRange(Math.Abs(m.Result.Point.Value.Y - (y + h / 2.0)), 0, 1);
    }

    [Fact]
    public void Scales_that_round_to_the_same_size_keep_the_one_closest_to_one()
    {
        // 1.001 and 1.0 both give 40x30; the reported scale must not depend on list order.
        foreach (double[] scales in new[] { new[] { 1.001, 1.0 }, new[] { 1.0, 1.001 }, new[] { 0.999, 1.001, 1.0 } })
        {
            using var finder = new OpenCvImageFinder(new ImageMatchingOptions { Scales = scales });
            MatchEvaluation m = Find(finder, Scenes.Bgr(Scenes.Scene((Scenes.Template(), 60, 60))), Target());
            Assert.Equal(1.0, m.Scale);
        }
    }

    [Fact]
    public void Scale_tie_order_prefers_closest_to_one_then_smaller()
    {
        static MatchEvaluation E(double score, double scale, int x = 0, int y = 0) =>
            new(FindResult.NoMatch, score, scale, x, y, 1, 1);

        Assert.True(OpenCvImageFinder.IsBetter(E(0.9, 1.0), E(0.9, 1.1)));
        Assert.True(OpenCvImageFinder.IsBetter(E(0.9, 0.9), E(0.9, 1.25)));
        Assert.True(OpenCvImageFinder.IsBetter(E(0.9, 0.9), E(0.9, 1.1))); // equally far from 1: smaller wins
        Assert.False(OpenCvImageFinder.IsBetter(E(0.9, 1.1), E(0.9, 0.9)));
        Assert.True(OpenCvImageFinder.IsBetter(E(0.91, 1.25), E(0.9, 1.0))); // a higher score always wins
        Assert.True(OpenCvImageFinder.IsBetter(E(0.9, 1, y: 1, x: 9), E(0.9, 1, y: 2, x: 0))); // topmost first
        Assert.True(OpenCvImageFinder.IsBetter(E(0.9, 1, y: 1, x: 3), E(0.9, 1, y: 1, x: 4))); // then leftmost
    }

    [Fact]
    public void Scale_larger_than_the_frame_is_skipped_not_an_error()
    {
        using var finder = new OpenCvImageFinder(new ImageMatchingOptions { Scales = [1.0, 100.0] });
        MatchEvaluation m = Find(finder, Scenes.Bgr(Scenes.Scene((Scenes.Template(), 5, 5))), Target());
        Assert.Equal(new MatchPoint(25, 20), m.Result.Point);
    }

    [Fact]
    public void Template_larger_than_the_frame_is_no_match()
    {
        using var finder = new OpenCvImageFinder(new ImageMatchingOptions { Scales = [1.0] });
        var tiny = new BgrImage(20, 20);
        Assert.Equal(FindResult.NoMatch, Find(finder, Scenes.Bgr(tiny), Target()).Result);
    }

    // --- negatives, thresholds ---

    [Fact]
    public void Frame_without_the_template_is_no_match_not_an_error()
    {
        using var finder = new OpenCvImageFinder();
        MatchEvaluation m = Find(finder, Scenes.Bgr(Scenes.Scene()), Target());
        Assert.Null(m.Result.Point);
        Assert.True(m.Score < 0.8, $"background score {m.Score}");
    }

    [Fact]
    public void Distractors_are_not_matched()
    {
        using var finder = new OpenCvImageFinder();
        BgrImage other = SyntheticImages.Pattern(Scenes.TemplateSeed + 1, 40, 30); // same size, different content
        BgrImage inverted = Scenes.Template();
        for (int i = 0; i < inverted.Pixels.Length; i++)
        {
            inverted.Pixels[i] = (byte)(255 - inverted.Pixels[i]);
        }

        // Half the template, half something else.
        BgrImage half = Scenes.Template();
        Buffer.BlockCopy(other.Pixels, 0, half.Pixels, 0, other.Pixels.Length / 2);

        var scene = Scenes.Scene((other, 20, 20), (inverted, 100, 100), (half, 200, 150));
        MatchEvaluation m = Find(finder, Scenes.Bgr(scene), Target(0.95));

        Assert.Null(m.Result.Point);
    }

    [Fact]
    public void Threshold_equality_matches_and_just_above_does_not()
    {
        using var finder = new OpenCvImageFinder();
        var scene = Scenes.Scene((SyntheticImages.Pattern(Scenes.TemplateSeed, 36, 27), 100, 100)); // scale 0.9: score < 1
        Frame frame = Scenes.Bgr(scene);
        double score = Find(finder, frame, Target(0.5)).Score;
        Assert.InRange(score, 0.5, 0.9999);

        Assert.NotNull(Find(finder, frame, Target(score)).Result.Point);
        Assert.Null(Find(finder, frame, Target(Math.BitIncrement(score))).Result.Point);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(-0.1)]
    [InlineData(1.0001)]
    public void Invalid_threshold_is_an_argument_error(double threshold)
    {
        using var finder = new OpenCvImageFinder();
        Assert.Throws<ArgumentOutOfRangeException>(() => Find(finder, Scenes.Bgr(Scenes.Scene()), Target(threshold)));
    }

    // --- ties ---

    [Fact]
    public void Exact_score_ties_select_topmost_then_leftmost()
    {
        // 3 columns x 3 rows, row-major.
        float[] sameRow = [0.1f, 0.9f, 0.9f, 0.2f, 0.3f, 0.4f, 0.5f, 0.6f, 0.7f];
        Assert.True(OpenCvImageFinder.TryBestOfResponse(sameRow, 3, out float s1, out int x1, out int y1));
        Assert.Equal((0.9f, 1, 0), (s1, x1, y1));

        float[] sameColumn = [0.1f, 0.2f, 0.3f, 0.9f, 0.4f, 0.5f, 0.9f, 0.6f, 0.7f];
        Assert.True(OpenCvImageFinder.TryBestOfResponse(sameColumn, 3, out _, out int x2, out int y2));
        Assert.Equal((0, 1), (x2, y2));

        float[] diagonal = [0.1f, 0.2f, 0.9f, 0.3f, 0.4f, 0.5f, 0.9f, 0.6f, 0.7f];
        Assert.True(OpenCvImageFinder.TryBestOfResponse(diagonal, 3, out _, out int x3, out int y3));
        Assert.Equal((2, 0), (x3, y3));
    }

    [Fact]
    public void A_one_float_step_higher_score_wins_over_an_earlier_cell()
    {
        float higher = MathF.BitIncrement(0.9f);
        float[] values = [0.1f, 0.9f, 0.2f, 0.3f, 0.4f, higher, 0.5f, 0.6f, 0.9f];
        Assert.True(OpenCvImageFinder.TryBestOfResponse(values, 3, out float score, out int x, out int y));
        Assert.Equal(higher, score);
        Assert.Equal((2, 1), (x, y));
    }

    [Fact]
    public void Non_finite_scores_are_ignored_when_selecting()
    {
        float[] values = [float.NaN, float.PositiveInfinity, 0.5f, float.NegativeInfinity];
        Assert.True(OpenCvImageFinder.TryBestOfResponse(values, 2, out float score, out int x, out int y));
        Assert.Equal((0.5f, 0, 1), (score, x, y));

        Assert.False(OpenCvImageFinder.TryBestOfResponse([float.NaN, float.PositiveInfinity], 2, out _, out _, out _));
    }

    [Fact]
    public void Identical_copies_resolve_to_one_of_the_valid_copies()
    {
        // Native scores of identical copies are not guaranteed to be bit-identical, so either copy is valid.
        using var finder = new OpenCvImageFinder(new ImageMatchingOptions { Scales = [1.0] });
        BgrImage t = Scenes.Template();

        MatchEvaluation sameRow = Find(finder, Scenes.Bgr(Scenes.Scene((t, 200, 40), (t, 30, 40))), Target());
        Assert.Contains(sameRow.Result.Point, new MatchPoint?[] { new(50, 55), new(220, 55) });

        MatchEvaluation sameColumn = Find(finder, Scenes.Bgr(Scenes.Scene((t, 100, 150), (t, 100, 30))), Target());
        Assert.Contains(sameColumn.Result.Point, new MatchPoint?[] { new(120, 45), new(120, 165) });

        MatchEvaluation diagonal = Find(finder, Scenes.Bgr(Scenes.Scene((t, 30, 150), (t, 200, 30))), Target());
        Assert.Contains(diagonal.Result.Point, new MatchPoint?[] { new(50, 165), new(220, 45) });
    }

    [Fact]
    public void Unique_match_is_reproducible_across_finders_and_calls()
    {
        Frame frame = Scenes.Bgr(Scenes.Scene((Scenes.Template(), 90, 90)));
        for (int run = 0; run < 3; run++)
        {
            using var finder = new OpenCvImageFinder();
            for (int i = 0; i < 3; i++)
            {
                Assert.Equal(new MatchPoint(110, 105), Find(finder, frame, Target()).Result.Point);
            }
        }
    }

    // --- frame formats ---

    [Fact]
    public void Every_colour_format_and_row_padding_give_the_same_result()
    {
        BgrImage scene = Scenes.Scene((Scenes.Template(), 111, 77));
        var expected = new MatchPoint(131, 92);
        using var finder = new OpenCvImageFinder();

        foreach (Frame frame in new[]
        {
            Scenes.Bgr(scene), Scenes.Rgb(scene), Scenes.Bgra(scene), Scenes.Bgra(scene, rgba: true), Scenes.PaddedBgr(scene, 17),
        })
        {
            Assert.Equal(expected, Find(finder, frame, Target()).Result.Point);
        }
    }

    [Fact]
    public void Gray_frame_is_matched_in_grayscale_mode()
    {
        BgrImage scene = Scenes.Scene((Scenes.Template(), 111, 77));
        using var finder = new OpenCvImageFinder(new ImageMatchingOptions { Grayscale = true });
        Assert.Equal(new MatchPoint(131, 92), Find(finder, Scenes.Gray(scene), Target()).Result.Point);
        Assert.Equal(new MatchPoint(131, 92), Find(finder, Scenes.Bgr(scene), Target()).Result.Point);
    }

    [Fact]
    public void Gray_frame_in_colour_mode_is_converted_without_error()
    {
        // A colour template against a gray frame is a weak comparison by design; only the conversion path is checked.
        BgrImage scene = Scenes.Scene((Scenes.Template(), 111, 77));
        using var finder = new OpenCvImageFinder();
        MatchEvaluation m = Find(finder, Scenes.Gray(scene), Target());
        Assert.True(double.IsFinite(m.Score));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Frame_with_non_opaque_alpha_is_rejected_not_matched(bool rgba)
    {
        BgrImage scene = Scenes.Scene((Scenes.Template(), 111, 77));
        Frame frame = Scenes.Bgra(scene, alpha: 255, rgba);
        byte[] data = frame.Pixels.ToArray();
        data[^1] = 254; // last pixel's alpha, deep inside the buffer
        var bad = Frame.CreatePacked(frame.Width, frame.Height, frame.Format, data);

        using var finder = new OpenCvImageFinder();
        Assert.Throws<FrameNotSupportedException>(() => Find(finder, bad, Target()));
        Assert.Equal(0, finder.Cache.Count); // rejected before any template was loaded
    }

    [Fact]
    public void Alpha_in_row_padding_is_not_inspected()
    {
        BgrImage scene = Scenes.Scene((Scenes.Template(), 111, 77));
        Frame opaque = Scenes.Bgra(scene);
        int stride = opaque.StrideBytes + 8;
        var data = new byte[stride * (opaque.Height - 1) + opaque.StrideBytes];
        Array.Fill(data, (byte)0);
        for (int y = 0; y < opaque.Height; y++)
        {
            opaque.Pixels.Span.Slice(y * opaque.StrideBytes, opaque.StrideBytes).CopyTo(data.AsSpan(y * stride));
        }

        using var finder = new OpenCvImageFinder();
        var padded = new Frame(opaque.Width, opaque.Height, FramePixelFormat.Bgra32, stride, data);
        Assert.Equal(new MatchPoint(131, 92), Find(finder, padded, Target()).Result.Point);
    }

    // --- cache behaviour at the finder level ---

    [Fact]
    public void Template_is_decoded_once_across_many_attempts()
    {
        int decodes = 0;
        using var finder = new OpenCvImageFinder(null, (s, i, g) =>
        {
            decodes++;
            return TemplateDecoder.Decode(s, i, g);
        });
        Frame frame = Scenes.Bgr(Scenes.Scene((Scenes.Template(), 10, 10)));
        for (int i = 0; i < 5; i++)
        {
            Find(finder, frame, Target());
        }

        Assert.Equal(1, decodes);
    }

    [Fact]
    public void Cache_cap_failure_is_an_error_and_not_a_no_match()
    {
        using var finder = new OpenCvImageFinder(new ImageMatchingOptions { CacheLimitBytes = 100 });
        Frame frame = Scenes.Bgr(Scenes.Scene((Scenes.Template(), 10, 10)));
        Assert.Throws<TemplateCacheLimitException>(() => Find(finder, frame, Target()));
        Assert.Equal(0, finder.Cache.Count);
    }

    [Fact]
    public async Task FindAsync_surfaces_errors_as_faulted_results()
    {
        using var finder = new OpenCvImageFinder();
        Frame frame = Scenes.Bgr(Scenes.Scene());
        await Assert.ThrowsAsync<TemplateException>(async () =>
            await finder.FindAsync(frame, new ImageTarget(Path.Combine(_dir.Path, "missing.png"), 0.8), CancellationToken.None));
    }

    [Fact]
    public async Task FindAsync_returns_the_public_result()
    {
        using var finder = new OpenCvImageFinder();
        FindResult r = await finder.FindAsync(Scenes.Bgr(Scenes.Scene((Scenes.Template(), 10, 10))), Target(), CancellationToken.None);
        Assert.Equal(new MatchPoint(30, 25), r.Point);
    }

    [Fact]
    public void Dispose_frees_cached_templates_and_rejects_further_use()
    {
        var finder = new OpenCvImageFinder();
        Find(finder, Scenes.Bgr(Scenes.Scene((Scenes.Template(), 10, 10))), Target());
        var mats = finder.Cache.Snapshot();
        Assert.Single(mats);

        finder.Dispose();
        finder.Dispose();

        Assert.All(mats, m => Assert.True(m.IsDisposed));
        Assert.Throws<ObjectDisposedException>(() => Find(finder, Scenes.Bgr(Scenes.Scene()), Target()));
    }

    // --- cancellation ---

    [Fact]
    public void Cancellation_before_the_call_does_no_work()
    {
        using var finder = new OpenCvImageFinder();
        int native = 0;
        finder.BeforeNativeMatch = () => native++;
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => Find(finder, Scenes.Bgr(Scenes.Scene()), Target(), cts.Token));
        Assert.Equal(0, native);
        Assert.Equal(0, finder.Cache.Count); // not even the template was loaded
    }

    [Fact]
    public void Cancellation_between_the_native_call_and_the_result_is_honoured()
    {
        using var finder = new OpenCvImageFinder();
        using var cts = new CancellationTokenSource();
        finder.AfterNativeMatch = cts.Cancel;
        Frame frame = Scenes.Bgr(Scenes.Scene((Scenes.Template(), 10, 10))); // an exact match is present

        Assert.Throws<OperationCanceledException>(() => Find(finder, frame, Target(), cts.Token));
    }

    [Fact]
    public void Cancellation_right_before_the_native_call_prevents_it()
    {
        using var finder = new OpenCvImageFinder();
        using var cts = new CancellationTokenSource();
        int native = 0;
        finder.BeforeNativeMatch = cts.Cancel;
        finder.AfterNativeMatch = () => native++;

        Assert.Throws<OperationCanceledException>(() =>
            Find(finder, Scenes.Bgr(Scenes.Scene((Scenes.Template(), 10, 10))), Target(), cts.Token));
        Assert.Equal(0, native);
    }

    [Fact]
    public async Task Cancelled_find_async_reports_cancellation()
    {
        using var finder = new OpenCvImageFinder();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await finder.FindAsync(Scenes.Bgr(Scenes.Scene()), Target(), cts.Token));
    }

    [Fact]
    public void Finder_stays_usable_and_disposable_after_a_cancelled_search()
    {
        var finder = new OpenCvImageFinder();
        using (var cts = new CancellationTokenSource())
        {
            finder.AfterNativeMatch = cts.Cancel;
            Frame frame = Scenes.Bgr(Scenes.Scene((Scenes.Template(), 10, 10)));
            Assert.Throws<OperationCanceledException>(() => Find(finder, frame, Target(), cts.Token));
        }

        finder.AfterNativeMatch = null;
        Assert.NotNull(Find(finder, Scenes.Bgr(Scenes.Scene((Scenes.Template(), 10, 10))), Target()).Result.Point);
        var mats = finder.Cache.Snapshot();
        finder.Dispose();
        Assert.All(mats, m => Assert.True(m.IsDisposed));
    }
}
