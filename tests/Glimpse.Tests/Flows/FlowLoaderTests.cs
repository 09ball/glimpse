using Glimpse.Core.Flows;

namespace Glimpse.Tests.Flows;

public class FlowLoaderTests
{
    private static string Wrap(string step, string version = "1") =>
        $$"""{ "formatVersion": {{version}}, "steps": [ {{step}} ] }""";

    private static string[] Errors(string json) =>
        Assert.Throws<FlowValidationException>(() => FlowLoader.Parse(json)).Errors.ToArray();

    [Fact]
    public void Image_step_gets_all_defaults()
    {
        Flow flow = FlowLoader.Parse(Wrap("""{ "type": "image", "image": "a.png" }"""));

        Assert.Equal(1, flow.FormatVersion);
        ImageStep step = Assert.IsType<ImageStep>(Assert.Single(flow.Steps));
        Assert.Equal(new ImageStep("a.png", 0.80, 10_000, false, 1, 30_000), step);
    }

    [Fact]
    public void Wait_step_gets_all_defaults()
    {
        Flow flow = FlowLoader.Parse(Wrap("""{ "type": "wait" }"""));

        WaitStep step = Assert.IsType<WaitStep>(Assert.Single(flow.Steps));
        Assert.Equal(new WaitStep(1_000, 30_000), step);
    }

    [Fact]
    public void Explicit_values_override_defaults()
    {
        Flow flow = FlowLoader.Parse("""
            { "formatVersion": 1, "steps": [
              { "type": "image", "image": "dir/b.png", "threshold": 0.95, "searchTimeoutMs": 2000,
                "optional": true, "clickCount": 3, "stepTimeoutMs": 5000 },
              { "type": "wait", "durationMs": 250, "stepTimeoutMs": 300 }
            ] }
            """);

        Assert.Equal(new ImageStep("dir/b.png", 0.95, 2_000, true, 3, 5_000), flow.Steps[0]);
        Assert.Equal(new WaitStep(250, 300), flow.Steps[1]);
    }

    [Theory]
    [InlineData("""{ "type": "image", "image": "a.png", "threshold": 0 }""", 0.0)]
    [InlineData("""{ "type": "image", "image": "a.png", "threshold": 1 }""", 1.0)]
    public void Threshold_bounds_are_inclusive(string step, double expected)
    {
        ImageStep parsed = Assert.IsType<ImageStep>(Assert.Single(FlowLoader.Parse(Wrap(step)).Steps));
        Assert.Equal(expected, parsed.Threshold);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("0")]
    [InlineData("-1")]
    public void Unsupported_version_is_rejected_with_a_clear_message(string version)
    {
        string[] errors = Errors(Wrap("""{ "type": "wait" }""", version));

        string message = Assert.Single(errors);
        Assert.Contains("unsupported formatVersion", message);
    }

    [Fact]
    public void Unsupported_version_skips_other_validation()
    {
        string[] errors = Errors("""{ "formatVersion": 2, "somethingNew": true }""");
        Assert.Single(errors);
    }

    [Theory]
    [InlineData("""{ "steps": [] }""", "formatVersion is required")]
    [InlineData("""{ "formatVersion": "1", "steps": [] }""", "formatVersion must be an integer")]
    [InlineData("""{ "formatVersion": 1.5, "steps": [] }""", "formatVersion must be an integer")]
    [InlineData("""{ "formatVersion": 1 }""", "steps is required")]
    [InlineData("""{ "formatVersion": 1, "steps": {} }""", "steps must be an array")]
    [InlineData("""{ "formatVersion": 1, "steps": [] }""", "at least one step")]
    [InlineData("""[]""", "must be a JSON object")]
    [InlineData("""{ "formatVersion": 1, "steps": [ 5 ] }""", "steps[0] must be an object")]
    public void Top_level_problems_are_rejected(string json, string expected)
    {
        Assert.Contains(Errors(json), e => e.Contains(expected));
    }

    [Theory]
    [InlineData("""{ "image": "a.png" }""", "steps[0].type is required")]
    [InlineData("""{ "type": "click" }""", "steps[0].type must be")]
    [InlineData("""{ "type": 3 }""", "steps[0].type must be")]
    [InlineData("""{ "type": "image" }""", "steps[0].image is required")]
    [InlineData("""{ "type": "image", "image": "" }""", "steps[0].image must be a non-empty string")]
    [InlineData("""{ "type": "image", "image": 4 }""", "steps[0].image must be a non-empty string")]
    public void Step_shape_problems_are_rejected(string step, string expected)
    {
        Assert.Contains(Errors(Wrap(step)), e => e.Contains(expected));
    }

    [Theory]
    [InlineData("""{ "type": "image", "image": "a.png", "extra": 1 }""", "unknown field steps[0].extra")]
    [InlineData("""{ "type": "wait", "image": "a.png" }""", "unknown field steps[0].image")]
    [InlineData("""{ "type": "image", "image": "a.png", "durationMs": 5 }""", "unknown field steps[0].durationMs")]
    public void Unknown_step_fields_are_rejected(string step, string expected)
    {
        Assert.Contains(Errors(Wrap(step)), e => e.Contains(expected));
    }

    [Fact]
    public void Unknown_top_level_field_is_rejected()
    {
        string[] errors = Errors("""{ "formatVersion": 1, "steps": [ { "type": "wait" } ], "name": "x" }""");
        Assert.Contains(errors, e => e.Contains("unknown field name"));
    }

    [Theory]
    [InlineData("-0.1")]
    [InlineData("1.01")]
    [InlineData("\"0.5\"")]
    [InlineData("null")]
    [InlineData("true")]
    public void Invalid_threshold_is_rejected(string value)
    {
        string step = $$"""{ "type": "image", "image": "a.png", "threshold": {{value}} }""";
        Assert.Contains(Errors(Wrap(step)), e => e.Contains("steps[0].threshold must be a number from 0 to 1"));
    }

    [Theory]
    [InlineData("clickCount", "0")]
    [InlineData("clickCount", "11")]
    [InlineData("clickCount", "1.5")]
    [InlineData("clickCount", "\"2\"")]
    [InlineData("searchTimeoutMs", "0")]
    [InlineData("searchTimeoutMs", "-5")]
    [InlineData("searchTimeoutMs", "100.5")]
    [InlineData("searchTimeoutMs", "99999999999")]
    [InlineData("stepTimeoutMs", "0")]
    [InlineData("stepTimeoutMs", "null")]
    public void Invalid_image_integers_are_rejected(string field, string value)
    {
        string step = $$"""{ "type": "image", "image": "a.png", "{{field}}": {{value}} }""";
        Assert.Contains(Errors(Wrap(step)), e => e.Contains($"steps[0].{field} must be an integer"));
    }

    [Theory]
    [InlineData("durationMs", "0")]
    [InlineData("durationMs", "-1")]
    [InlineData("durationMs", "1.5")]
    [InlineData("stepTimeoutMs", "0")]
    public void Invalid_wait_integers_are_rejected(string field, string value)
    {
        string step = $$"""{ "type": "wait", "{{field}}": {{value}} }""";
        Assert.Contains(Errors(Wrap(step)), e => e.Contains($"steps[0].{field} must be an integer"));
    }

    [Theory]
    [InlineData("""{ "type": "image", "image": "a.png", "searchTimeoutMs": 1, "stepTimeoutMs": 1 }""")]
    [InlineData("""{ "type": "image", "image": "a.png", "searchTimeoutMs": 2147483647, "stepTimeoutMs": 2147483647 }""")]
    [InlineData("""{ "type": "wait", "durationMs": 1, "stepTimeoutMs": 1 }""")]
    [InlineData("""{ "type": "wait", "durationMs": 2147483647, "stepTimeoutMs": 2147483647 }""")]
    [InlineData("""{ "type": "wait", "stepTimeoutMs": 2147483647 }""")]
    public void Time_fields_accept_the_inclusive_int32_range(string step)
    {
        Assert.Single(FlowLoader.Parse(Wrap(step)).Steps);
    }

    [Theory]
    [InlineData("""{ "type": "image", "image": "a.png", "searchTimeoutMs": 2147483648 }""", "searchTimeoutMs")]
    [InlineData("""{ "type": "image", "image": "a.png", "stepTimeoutMs": 2147483648 }""", "stepTimeoutMs")]
    [InlineData("""{ "type": "wait", "durationMs": 2147483648 }""", "durationMs")]
    [InlineData("""{ "type": "wait", "stepTimeoutMs": 2147483648 }""", "stepTimeoutMs")]
    public void Time_fields_above_int32_maximum_are_rejected(string step, string field)
    {
        Assert.Contains(Errors(Wrap(step)), e => e.Contains($"steps[0].{field} must be an integer from 1 to 2147483647"));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("\"true\"")]
    [InlineData("null")]
    public void Non_boolean_optional_is_rejected(string value)
    {
        string step = $$"""{ "type": "image", "image": "a.png", "optional": {{value}} }""";
        Assert.Contains(Errors(Wrap(step)), e => e.Contains("steps[0].optional must be true or false"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public void Click_count_bounds_are_inclusive(int count)
    {
        string step = $$"""{ "type": "image", "image": "a.png", "clickCount": {{count}} }""";
        ImageStep parsed = Assert.IsType<ImageStep>(Assert.Single(FlowLoader.Parse(Wrap(step)).Steps));
        Assert.Equal(count, parsed.ClickCount);
    }

    [Fact]
    public void Search_timeout_above_step_timeout_is_rejected()
    {
        string step = """{ "type": "image", "image": "a.png", "searchTimeoutMs": 6000, "stepTimeoutMs": 5000 }""";
        Assert.Contains(Errors(Wrap(step)), e => e.Contains("searchTimeoutMs (6000) must not exceed stepTimeoutMs (5000)"));
    }

    [Fact]
    public void Default_search_timeout_is_compared_with_a_small_step_timeout()
    {
        string step = """{ "type": "image", "image": "a.png", "stepTimeoutMs": 5000 }""";
        Assert.Contains(Errors(Wrap(step)), e => e.Contains("searchTimeoutMs (10000) must not exceed stepTimeoutMs (5000)"));
    }

    [Fact]
    public void Search_timeout_equal_to_step_timeout_is_accepted()
    {
        string step = """{ "type": "image", "image": "a.png", "searchTimeoutMs": 5000, "stepTimeoutMs": 5000 }""";
        Assert.Equal(5000, Assert.IsType<ImageStep>(Assert.Single(FlowLoader.Parse(Wrap(step)).Steps)).SearchTimeoutMs);
    }

    [Fact]
    public void Wait_duration_above_step_timeout_is_rejected()
    {
        Assert.Contains(
            Errors(Wrap("""{ "type": "wait", "durationMs": 2000, "stepTimeoutMs": 1000 }""")),
            e => e.Contains("durationMs (2000) must not exceed stepTimeoutMs (1000)"));
    }

    [Fact]
    public void Default_wait_duration_is_compared_with_a_small_step_timeout()
    {
        Assert.Contains(
            Errors(Wrap("""{ "type": "wait", "stepTimeoutMs": 500 }""")),
            e => e.Contains("durationMs (1000) must not exceed stepTimeoutMs (500)"));
    }

    [Fact]
    public void All_problems_are_reported_together_with_locations()
    {
        string json = """
            { "formatVersion": 1, "steps": [
              { "type": "image", "image": "a.png", "threshold": 2 },
              { "type": "wait", "durationMs": 0 },
              { "type": "nope" }
            ] }
            """;

        string[] errors = Errors(json);

        Assert.Equal(3, errors.Length);
        Assert.Contains(errors, e => e.StartsWith("steps[0].threshold"));
        Assert.Contains(errors, e => e.StartsWith("steps[1].durationMs"));
        Assert.Contains(errors, e => e.StartsWith("steps[2].type"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("""{ "formatVersion": 1, "steps": [ { "type": "wait" }, ] }""")]
    [InlineData("{ \"formatVersion\": 1, // c\n \"steps\": [ { \"type\": \"wait\" } ] }")]
    public void Malformed_json_is_rejected(string json)
    {
        Assert.Contains(Errors(json), e => e.StartsWith("invalid JSON"));
    }

    [Fact]
    public void Duplicate_properties_are_rejected()
    {
        Assert.Contains(
            Errors("""{ "formatVersion": 1, "steps": [ { "type": "wait", "durationMs": 1, "durationMs": 2 } ] }"""),
            e => e.StartsWith("invalid JSON"));
    }

    [Fact]
    public void Image_path_syntax_is_checked_by_parse()
    {
        Assert.Contains(
            Errors(Wrap("""{ "type": "image", "image": "../a.png" }""")),
            e => e.Contains("steps[0].image '../a.png'"));
    }
}
