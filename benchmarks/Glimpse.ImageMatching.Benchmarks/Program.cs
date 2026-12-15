using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text.Json;
using Glimpse.Adapters.Imaging;
using Glimpse.Core.Running;
using Glimpse.Synthetic;
using OpenCvSharp;

namespace Glimpse.ImageMatching.Benchmarks;

/// <summary>
/// Opt-in, reproducible benchmark of the OpenCV image finder on a synthetic corpus. It writes one versioned JSON
/// document to stdout (progress goes to stderr). It is not part of `dotnet test`.
/// Usage: dotnet run -c Release --project benchmarks/Glimpse.ImageMatching.Benchmarks -- [--seed N] [--positives N]
/// [--negatives N] [--repeats N] [--commit SHA] [--quick]
/// </summary>
internal static class Program
{
    private const int SchemaVersion = 1;
    private const string CorpusGeneratorVersion = "synthetic-v1";
    private const double Threshold = 0.8; // the Flow v1 default threshold

    private static readonly (int W, int H)[] FrameSizes = [(640, 360), (1280, 720), (1920, 1080)];
    private static readonly (int W, int H)[] TemplateSizes = [(48, 48), (96, 64), (160, 120)];
    private static readonly double[] OnGridScales = [0.8, 0.9, 1.0, 1.1, 1.25];
    private static readonly double[] OffGridScales = [0.85, 1.05, 1.18];

    private sealed record Config(string Name, bool Grayscale, double[] Scales);

    private sealed record Fixture(
        string Group, int FrameWidth, int FrameHeight, bool Positive, double Scale, int TemplateIndex,
        int ExpectedX, int ExpectedY, Frame Frame);

    private static int Main(string[] args)
    {
        var o = Options.Parse(args);
        if (o is null)
        {
            Console.Error.WriteLine("usage: [--seed N] [--positives N] [--negatives N] [--repeats N] [--commit SHA] [--quick]");
            return 2;
        }

        using var dir = new TempFolder();
        Corpus corpus = BuildCorpus(o, dir.Path);

        Config[] configs =
        [
            new("color+provisional-grid", false, ImageMatchingOptions.ProvisionalScales.ToArray()),
            new("gray+provisional-grid", true, ImageMatchingOptions.ProvisionalScales.ToArray()),
            new("color+scale-1-only", false, [1.0]),
            new("gray+scale-1-only", true, [1.0]),
        ];

        var results = new List<object>();
        foreach (Config config in configs)
        {
            Console.Error.WriteLine($"config {config.Name}");
            results.Add(RunConfig(config, corpus, o));
        }

        var document = new
        {
            schemaVersion = SchemaVersion,
            provisional = new
            {
                note = "Color/BGR matching and the five-scale grid (0.8, 0.9, 1.0, 1.1, 1.25) are owner-approved provisional defaults. "
                       + "Grayscale remains an unselected optimization candidate. "
                       + "No performance target is finalized. "
                       + "Synthetic benchmark results are not production-performance claims.",
                scaleGrid = ImageMatchingOptions.ProvisionalScales,
                colorMode = "color (BGR)",
            },
            source = Source(o),
            environment = EnvironmentInfo(),
            corpus = new
            {
                generator = CorpusGeneratorVersion,
                seed = o.Seed,
                hash = corpus.Hash,
                frameSizes = FrameSizes.Select(s => $"{s.W}x{s.H}"),
                templateSizes = TemplateSizes.Select(s => $"{s.W}x{s.H}"),
                onGridScales = OnGridScales,
                offGridScales = OffGridScales,
                positivesPerFrameSize = o.Positives,
                negativesPerFrameSize = o.Negatives,
                fixtureCount = corpus.Fixtures.Count,
            },
            matcher = new
            {
                algorithm = "TM_CCOEFF_NORMED",
                threshold = Threshold,
                interpolation = "INTER_AREA when scale < 1, otherwise INTER_LINEAR",
                warmRepeatsPerFixture = o.Repeats,
            },
            results,
            processPeakWorkingSetBytes = Process.GetCurrentProcess().PeakWorkingSet64,
        };

        Console.Out.WriteLine(JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }

    // --- corpus ---

    private sealed record Corpus(List<Fixture> Fixtures, List<(string Path, int W, int H)> Templates, string Hash);

    private static Corpus BuildCorpus(Options o, string dir)
    {
        var rng = new SplitMix64(o.Seed);
        var fixtures = new List<Fixture>();
        var templates = new List<(string, int, int)>();
        ulong hash = 0xCBF29CE484222325UL;

        void Mix(ReadOnlySpan<byte> data)
        {
            foreach (byte b in data)
            {
                hash = (hash ^ b) * 0x100000001B3UL;
            }
        }

        int templateIndex = 0;
        foreach (var (fw, fh) in FrameSizes)
        {
            var scenarioCount = o.Positives + o.Negatives;
            for (int i = 0; i < scenarioCount; i++)
            {
                bool positive = i < o.Positives;
                var (tw, th) = TemplateSizes[i % TemplateSizes.Length];
                ulong templateSeed = rng.Next();
                bool offGrid = positive && i % 4 == 3;
                double[] pool = offGrid ? OffGridScales : OnGridScales;
                double scale = positive ? pool[rng.Next(pool.Length)] : 1.0;

                BgrImage template = SyntheticImages.Pattern(templateSeed, tw, th);
                byte[] png = PngBuilder.EncodeRgb(template);
                string path = Path.Combine(dir, $"t{templateIndex++}.png");
                File.WriteAllBytes(path, png);
                templates.Add((path, tw, th));
                Mix(png);

                int rw = Math.Max(1, (int)Math.Round(tw * scale, MidpointRounding.AwayFromZero));
                int rh = Math.Max(1, (int)Math.Round(th * scale, MidpointRounding.AwayFromZero));

                BgrImage scene = SyntheticImages.Background(rng.Next(), fw, fh, cell: 6 + rng.Next(10));
                var taken = new List<(int X, int Y, int W, int H)>();
                int x = rng.Next(fw - rw + 1);
                int y = rng.Next(fh - rh + 1);
                if (positive)
                {
                    scene.Paste(SyntheticImages.Pattern(templateSeed, rw, rh), x, y);
                    taken.Add((x, y, rw, rh));
                }

                // Distractors: same size as the resized template but different content.
                for (int d = 0; d < 3; d++)
                {
                    BgrImage distractor = SyntheticImages.Pattern(rng.Next(), rw, rh);
                    for (int attempt = 0; attempt < 20; attempt++)
                    {
                        int dx = rng.Next(fw - rw + 1);
                        int dy = rng.Next(fh - rh + 1);
                        if (taken.All(t => dx >= t.X + t.W || dx + rw <= t.X || dy >= t.Y + t.H || dy + rh <= t.Y))
                        {
                            scene.Paste(distractor, dx, dy);
                            taken.Add((dx, dy, rw, rh));
                            break;
                        }
                    }
                }

                Mix(scene.Pixels);
                string group = !positive ? "negative" : offGrid ? "positive-off-grid" : scale == 1.0 ? "positive-scale-1" : "positive-on-grid-resized";
                fixtures.Add(new Fixture(
                    group, fw, fh, positive, scale, templates.Count - 1,
                    x + rw / 2, y + rh / 2,
                    Frame.CreatePacked(fw, fh, FramePixelFormat.Bgr24, scene.Pixels)));
            }
        }

        return new Corpus(fixtures, templates, hash.ToString("x16"));
    }

    // --- measurements ---

    private static object RunConfig(Config config, Corpus corpus, Options o)
    {
        var options = new ImageMatchingOptions { Grayscale = config.Grayscale, Scales = config.Scales };
        var perFrameSize = new List<object>();

        foreach (var (fw, fh) in FrameSizes)
        {
            List<Fixture> fixtures = corpus.Fixtures.Where(f => f.FrameWidth == fw && f.FrameHeight == fh).ToList();

            // Cold: a fresh cache decodes every template once (file read + preflight + decode).
            var coldMs = new List<double>();
            long cacheBytes = 0;
            foreach (Fixture f in fixtures)
            {
                using var cache = new TemplateCache(options.CacheLimitBytes, options.Grayscale);
                var sw = Stopwatch.StartNew();
                cache.GetOrLoad(corpus.Templates[f.TemplateIndex].Path);
                coldMs.Add(sw.Elapsed.TotalMilliseconds);
                cacheBytes = Math.Max(cacheBytes, cache.BytesUsed);
            }

            // Warm: the template is already cached; only matching is timed.
            var warmMs = new List<double>();
            var allocBytes = new List<double>();
            var accuracy = new Dictionary<string, Accumulator>();
            using var finder = new OpenCvImageFinder(options);
            foreach (Fixture f in fixtures)
            {
                var target = new ImageTarget(corpus.Templates[f.TemplateIndex].Path, Threshold);
                finder.Evaluate(f.Frame, target, CancellationToken.None); // loads the template (excluded from warm timings)

                MatchEvaluation last = default;
                for (int r = 0; r < o.Repeats; r++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    var sw = Stopwatch.StartNew();
                    last = finder.Evaluate(f.Frame, target, CancellationToken.None);
                    warmMs.Add(sw.Elapsed.TotalMilliseconds);
                    allocBytes.Add(GC.GetAllocatedBytesForCurrentThread() - before);
                }

                if (!accuracy.TryGetValue(f.Group, out Accumulator? acc))
                {
                    accuracy[f.Group] = acc = new Accumulator();
                }

                acc.Add(f, last);
            }

            perFrameSize.Add(new
            {
                frame = $"{fw}x{fh}",
                fixtures = fixtures.Count,
                accuracy = accuracy.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => kv.Value.Summary()),
                coldDecodeMs = Percentiles(coldMs),
                warmMatchMs = Percentiles(warmMs),
                warmManagedAllocBytesPerCall = new { mean = allocBytes.Average(), max = allocBytes.Max() },
                cachedTemplateBytesMax = cacheBytes,
            });
        }

        return new
        {
            config = config.Name,
            grayscale = config.Grayscale,
            scales = config.Scales,
            perFrameSize,
            processPeakWorkingSetBytesSoFar = Process.GetCurrentProcess().PeakWorkingSet64,
        };
    }

    private sealed class Accumulator
    {
        private int _total;
        private int _matched;
        private int _within1;
        private double _maxError;
        private double _minScore = double.PositiveInfinity;
        private double _maxScore = double.NegativeInfinity;

        public void Add(Fixture f, MatchEvaluation m)
        {
            _total++;
            if (double.IsFinite(m.Score))
            {
                _minScore = Math.Min(_minScore, m.Score);
                _maxScore = Math.Max(_maxScore, m.Score);
            }

            if (m.Result.Point is { } p)
            {
                _matched++;
                if (f.Positive)
                {
                    double error = Math.Max(Math.Abs(p.X - f.ExpectedX), Math.Abs(p.Y - f.ExpectedY));
                    _maxError = Math.Max(_maxError, error);
                    if (error <= 1)
                    {
                        _within1++;
                    }
                }
            }
        }

        public object Summary() => new
        {
            fixtures = _total,
            matched = _matched,
            matchedWithin1px = _within1,
            maxLocalizationErrorPx = _matched > 0 ? _maxError : (double?)null,
            minConfidence = double.IsFinite(_minScore) ? _minScore : (double?)null,
            maxConfidence = double.IsFinite(_maxScore) ? _maxScore : (double?)null,
        };
    }

    private static object Percentiles(List<double> values)
    {
        double[] s = [.. values.Order()];
        double P(double q) => s[Math.Clamp((int)Math.Ceiling(q * s.Length) - 1, 0, s.Length - 1)]; // nearest rank
        return new { count = s.Length, p50 = P(0.50), p95 = P(0.95), p99 = P(0.99), max = s[^1], mean = s.Average() };
    }

    // --- provenance ---

    private static object Source(Options o) => new
    {
        commit = o.Commit ?? Git("rev-parse HEAD") ?? "unknown",
        workingTreeDirty = o.Commit is null ? (Git("status --porcelain") is { Length: > 0 } ? (bool?)true : false) : null,
        note = "A dirty tree means the commit alone does not reproduce this run.",
    };

    private static string? Git(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("git", args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using Process p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit();
            return p.ExitCode == 0 ? output : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static object EnvironmentInfo()
    {
        string build = Cv2.GetBuildInformation();
        string? versionLine = build.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Version control", StringComparison.Ordinal) || l.StartsWith("General configuration", StringComparison.Ordinal));
        return new
        {
            os = RuntimeInformation.OSDescription,
            kernel = File.Exists("/proc/sys/kernel/osrelease") ? File.ReadAllText("/proc/sys/kernel/osrelease").Trim() : System.Environment.OSVersion.VersionString,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            cpu = CpuName(),
            logicalProcessors = System.Environment.ProcessorCount,
            dotnet = RuntimeInformation.FrameworkDescription,
            opencvSharpManagedVersion = typeof(Mat).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion,
            opencvNativeVersion = Cv2.GetVersionString(),
            opencvNativeBuildHeader = versionLine,
            opencvNumThreads = Cv2.GetNumThreads(),
            opencvNumberOfCpus = Cv2.GetNumberOfCpus(),
            opencvUseOptimized = Cv2.UseOptimized(),
            dotnetSimd = new
            {
                vectorHardwareAccelerated = System.Numerics.Vector.IsHardwareAccelerated,
                avx2 = Avx2.IsSupported,
                sse42 = Sse42.IsSupported,
            },
            gcServer = System.Runtime.GCSettings.IsServerGC,
        };
    }

    private static string CpuName()
    {
        try
        {
            if (File.Exists("/proc/cpuinfo"))
            {
                string? line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
                if (line is not null)
                {
                    return line[(line.IndexOf(':') + 1)..].Trim();
                }
            }
        }
        catch (IOException)
        {
        }

        return System.Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unknown";
    }

    private sealed record Options(ulong Seed, int Positives, int Negatives, int Repeats, string? Commit)
    {
        public static Options? Parse(string[] args)
        {
            ulong seed = 20260101;
            int positives = 8;
            int negatives = 4;
            int repeats = 5;
            string? commit = null;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--seed" when i + 1 < args.Length && ulong.TryParse(args[++i], out ulong s):
                        seed = s;
                        break;
                    case "--positives" when i + 1 < args.Length && int.TryParse(args[++i], out int p) && p >= 1:
                        positives = p;
                        break;
                    case "--negatives" when i + 1 < args.Length && int.TryParse(args[++i], out int n) && n >= 1:
                        negatives = n;
                        break;
                    case "--repeats" when i + 1 < args.Length && int.TryParse(args[++i], out int r) && r >= 1:
                        repeats = r;
                        break;
                    case "--commit" when i + 1 < args.Length:
                        commit = args[++i];
                        break;
                    case "--quick":
                        positives = 4;
                        negatives = 2;
                        repeats = 2;
                        break;
                    default:
                        return null;
                }
            }

            return new Options(seed, positives, negatives, repeats, commit);
        }
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "glimpse-bench-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
