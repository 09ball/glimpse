using System.Buffers;
using Glimpse.Core.Running;
using OpenCvSharp;

namespace Glimpse.Adapters.Imaging;

/// <summary>The best candidate of one search. Confidence and scale stay internal; <see cref="FindResult"/> is unchanged.</summary>
internal readonly record struct MatchEvaluation(FindResult Result, double Score, double Scale, int X, int Y, int Width, int Height);

/// <summary>
/// Template matching with OpenCV (<c>TM_CCOEFF_NORMED</c>) over a scale grid. One instance serves one run: it owns
/// a per-run template cache and must be disposed. Calls are serialized; it is not meant for concurrent use.
/// </summary>
/// <remarks>
/// Native OpenCV calls are synchronous and cannot be interrupted mid-call, so cancellation is checked before and
/// immediately after each of them. The result is the highest finite score that is at least the threshold; exact
/// score ties go to the scale closest to 1, then the smaller scale, then the topmost, then the leftmost match.
/// The returned point is the centre of the matched, resized template rectangle (<c>left + width / 2</c>, integer division).
/// </remarks>
public sealed class OpenCvImageFinder : IFinder, IDisposable
{
    private readonly object _gate = new();
    private readonly ImageMatchingOptions _options;
    private readonly TemplateCache _cache;
    private bool _disposed;

    public OpenCvImageFinder(ImageMatchingOptions? options = null)
        : this(options, decoder: null)
    {
    }

    internal OpenCvImageFinder(ImageMatchingOptions? options, TemplateCache.Decoder? decoder)
    {
        _options = options ?? new ImageMatchingOptions();
        _options.Validate();
        _cache = new TemplateCache(_options.CacheLimitBytes, _options.Grayscale, decoder);
    }

    /// <summary>Test hook: runs right after each native template-matching call returns.</summary>
    internal Action? AfterNativeMatch { get; set; }

    /// <summary>Test hook: runs right before each native template-matching call.</summary>
    internal Action? BeforeNativeMatch { get; set; }

    internal TemplateCache Cache => _cache;

    internal bool IsDisposed
    {
        get
        {
            lock (_gate)
            {
                return _disposed;
            }
        }
    }

    public ValueTask<FindResult> FindAsync(Frame frame, ImageTarget target, CancellationToken cancellationToken)
    {
        try
        {
            return ValueTask.FromResult(Evaluate(frame, target, cancellationToken).Result);
        }
        catch (Exception e)
        {
            return ValueTask.FromException<FindResult>(e);
        }
    }

    internal MatchEvaluation Evaluate(Frame frame, ImageTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(target);
        if (!double.IsFinite(target.Threshold) || target.Threshold < 0 || target.Threshold > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "threshold must be a number from 0 to 1");
        }

        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            RejectNonOpaqueAlpha(frame);
            cancellationToken.ThrowIfCancellationRequested();

            Mat template = _cache.GetOrLoad(target.ImagePath);
            cancellationToken.ThrowIfCancellationRequested();

            using MemoryHandle pin = frame.Pixels.Pin();
            using var source = WrapFrame(frame, pin);
            using var prepared = ConvertFrame(frame, source);
            Mat haystack = prepared ?? source;
            cancellationToken.ThrowIfCancellationRequested();

            return Search(haystack, template, target.Threshold, cancellationToken);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _cache.Dispose();
        }
    }

    private MatchEvaluation Search(Mat haystack, Mat template, double threshold, CancellationToken cancellationToken)
    {
        MatchEvaluation? best = null;
        foreach ((double scale, int width, int height) in PlanScales(template.Width, template.Height, haystack.Width, haystack.Height))
        {
            cancellationToken.ThrowIfCancellationRequested();

            Mat? resized = null;
            Mat? response = null;
            try
            {
                Mat probe = template;
                if (width != template.Width || height != template.Height)
                {
                    resized = new Mat();
                    Cv2.Resize(template, resized, new Size(width, height), 0, 0, scale < 1 ? InterpolationFlags.Area : InterpolationFlags.Linear);
                    probe = resized;
                    cancellationToken.ThrowIfCancellationRequested();
                }

                response = new Mat();
                BeforeNativeMatch?.Invoke();
                cancellationToken.ThrowIfCancellationRequested();
                Cv2.MatchTemplate(haystack, probe, response, TemplateMatchModes.CCoeffNormed);
                AfterNativeMatch?.Invoke();
                cancellationToken.ThrowIfCancellationRequested();

                if (TryBestOfResponse(response, out float score, out int x, out int y))
                {
                    var candidate = new MatchEvaluation(FindResult.NoMatch, score, scale, x, y, width, height);
                    if (best is null || IsBetter(candidate, best.Value))
                    {
                        best = candidate;
                    }
                }
            }
            finally
            {
                response?.Dispose();
                resized?.Dispose();
            }
        }

        if (best is { } b && b.Score >= threshold)
        {
            return b with { Result = FindResult.Match(new MatchPoint(b.X + b.Width / 2, b.Y + b.Height / 2)) };
        }

        return best is { } nonMatching
            ? nonMatching with { Result = FindResult.NoMatch }
            : new MatchEvaluation(FindResult.NoMatch, double.NaN, double.NaN, 0, 0, 0, 0);
    }

    /// <summary>
    /// The distinct template sizes to try, as (scale, width, height). When two scales round to the same size the
    /// one closest to 1 (then the smaller) is kept, so the scale of a result does not depend on list order.
    /// Sizes larger than the frame are dropped.
    /// </summary>
    private IEnumerable<(double Scale, int Width, int Height)> PlanScales(int templateW, int templateH, int frameW, int frameH)
    {
        var bySize = new Dictionary<(int, int), double>();
        foreach (double scale in _options.Scales)
        {
            int w = RoundSize(templateW * scale);
            int h = RoundSize(templateH * scale);
            if (w > frameW || h > frameH)
            {
                continue;
            }

            if (!bySize.TryGetValue((w, h), out double existing) || ScaleIsPreferred(scale, existing))
            {
                bySize[(w, h)] = scale;
            }
        }

        return bySize.Select(kv => (kv.Value, kv.Key.Item1, kv.Key.Item2)).OrderBy(t => t.Value);
    }

    private static int RoundSize(double value) => (int)Math.Max(1, Math.Round(value, MidpointRounding.AwayFromZero));

    private static bool ScaleIsPreferred(double candidate, double existing)
    {
        double dc = Math.Abs(candidate - 1);
        double de = Math.Abs(existing - 1);
        return dc != de ? dc < de : candidate < existing;
    }

    /// <summary>Total order: higher score, then scale closest to 1, then smaller scale, then topmost, then leftmost.</summary>
    internal static bool IsBetter(MatchEvaluation a, MatchEvaluation b)
    {
        if (a.Score != b.Score)
        {
            return a.Score > b.Score;
        }

        if (a.Scale != b.Scale)
        {
            return ScaleIsPreferred(a.Scale, b.Scale);
        }

        return a.Y != b.Y ? a.Y < b.Y : a.X < b.X;
    }

    /// <summary>First (topmost, then leftmost) position of the highest finite score. False when no score is finite.</summary>
    private static bool TryBestOfResponse(Mat response, out float score, out int x, out int y) =>
        TryBestOfResponse(response.AsSpan<float>(), response.Cols, out score, out x, out y);

    /// <summary>
    /// Selects over a row-major response of <paramref name="cols"/> columns. Only a strictly greater finite score
    /// replaces the current best, so exact ties keep the earliest (topmost, then leftmost) cell.
    /// </summary>
    internal static bool TryBestOfResponse(ReadOnlySpan<float> values, int cols, out float score, out int x, out int y)
    {
        score = float.NegativeInfinity;
        x = y = 0;
        bool any = false;
        for (int i = 0; i < values.Length; i++)
        {
            float v = values[i];
            if (float.IsFinite(v) && (!any || v > score))
            {
                any = true;
                score = v;
                y = i / cols;
                x = i % cols;
            }
        }

        return any;
    }

    private static void RejectNonOpaqueAlpha(Frame frame)
    {
        if (frame.Format is not (FramePixelFormat.Rgba32 or FramePixelFormat.Bgra32))
        {
            return;
        }

        ReadOnlySpan<byte> pixels = frame.Pixels.Span;
        int rowBytes = frame.Width * 4;
        for (int row = 0; row < frame.Height; row++)
        {
            ReadOnlySpan<byte> line = pixels.Slice(row * frame.StrideBytes, rowBytes);
            for (int i = 3; i < line.Length; i += 4)
            {
                if (line[i] != 255)
                {
                    throw new FrameNotSupportedException("frame has non-opaque alpha; frames must be fully opaque");
                }
            }
        }
    }

    private static unsafe Mat WrapFrame(Frame frame, MemoryHandle pin)
    {
        MatType type = frame.Format switch
        {
            FramePixelFormat.Gray8 => MatType.CV_8UC1,
            FramePixelFormat.Rgb24 or FramePixelFormat.Bgr24 => MatType.CV_8UC3,
            _ => MatType.CV_8UC4,
        };
        return Mat.FromPixelData(frame.Height, frame.Width, type, (IntPtr)pin.Pointer, frame.StrideBytes);
    }

    /// <summary>The frame in the matching colour space, or null when the wrapped frame can be used as is.</summary>
    private Mat? ConvertFrame(Frame frame, Mat source)
    {
        bool gray = _options.Grayscale;
        ColorConversionCodes? code = frame.Format switch
        {
            FramePixelFormat.Gray8 => gray ? null : ColorConversionCodes.GRAY2BGR,
            FramePixelFormat.Bgr24 => gray ? ColorConversionCodes.BGR2GRAY : null,
            FramePixelFormat.Rgb24 => gray ? ColorConversionCodes.RGB2GRAY : ColorConversionCodes.RGB2BGR,
            FramePixelFormat.Bgra32 => gray ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGRA2BGR,
            _ => gray ? ColorConversionCodes.RGBA2GRAY : ColorConversionCodes.RGBA2BGR,
        };
        if (code is null)
        {
            return null;
        }

        var converted = new Mat();
        try
        {
            Cv2.CvtColor(source, converted, code.Value);
            return converted;
        }
        catch
        {
            converted.Dispose();
            throw;
        }
    }
}

/// <summary>Creates one <see cref="OpenCvImageFinder"/> per run. Construction does no decoding and loads no native code.</summary>
public sealed class OpenCvImageFinderFactory(ImageMatchingOptions? options = null) : IFinderFactory
{
    public IFinder Create() => new OpenCvImageFinder(options);
}
