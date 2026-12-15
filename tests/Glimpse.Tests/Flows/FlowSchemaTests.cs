using System.Globalization;
using System.Text.Json;
using Glimpse.Core.Flows;

namespace Glimpse.Tests.Flows;

/// <summary>Keeps docs/flow-v1.schema.json, docs/spec.md and the loader in agreement.</summary>
public class FlowSchemaTests
{
    private static JsonElement LoadSchema()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "docs", "flow-v1.schema.json");
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement.Clone();
    }

    private static JsonElement ImageProps(JsonElement schema) => schema.GetProperty("$defs").GetProperty("imageStep").GetProperty("properties");

    private static JsonElement WaitProps(JsonElement schema) => schema.GetProperty("$defs").GetProperty("waitStep").GetProperty("properties");

    [Fact]
    public void Schema_defaults_match_the_defaults_in_code()
    {
        JsonElement schema = LoadSchema();
        JsonElement image = ImageProps(schema);
        JsonElement wait = WaitProps(schema);

        Assert.Equal(FlowDefaults.Threshold, image.GetProperty("threshold").GetProperty("default").GetDouble());
        Assert.Equal(FlowDefaults.SearchTimeoutMs, image.GetProperty("searchTimeoutMs").GetProperty("default").GetInt32());
        Assert.Equal(FlowDefaults.Optional, image.GetProperty("optional").GetProperty("default").GetBoolean());
        Assert.Equal(FlowDefaults.ClickCount, image.GetProperty("clickCount").GetProperty("default").GetInt32());
        Assert.Equal(FlowDefaults.StepTimeoutMs, image.GetProperty("stepTimeoutMs").GetProperty("default").GetInt32());
        Assert.Equal(FlowDefaults.WaitDurationMs, wait.GetProperty("durationMs").GetProperty("default").GetInt32());
        Assert.Equal(FlowDefaults.StepTimeoutMs, wait.GetProperty("stepTimeoutMs").GetProperty("default").GetInt32());
    }

    [Fact]
    public void Loaded_model_defaults_equal_the_schema_defaults()
    {
        JsonElement schema = LoadSchema();
        JsonElement image = ImageProps(schema);
        JsonElement wait = WaitProps(schema);

        Flow flow = FlowLoader.Parse("""
            { "formatVersion": 1, "steps": [ { "type": "image", "image": "a.png" }, { "type": "wait" } ] }
            """);

        var imageStep = Assert.IsType<ImageStep>(flow.Steps[0]);
        Assert.Equal(image.GetProperty("threshold").GetProperty("default").GetDouble(), imageStep.Threshold);
        Assert.Equal(image.GetProperty("searchTimeoutMs").GetProperty("default").GetInt32(), imageStep.SearchTimeoutMs);
        Assert.Equal(image.GetProperty("optional").GetProperty("default").GetBoolean(), imageStep.Optional);
        Assert.Equal(image.GetProperty("clickCount").GetProperty("default").GetInt32(), imageStep.ClickCount);
        Assert.Equal(image.GetProperty("stepTimeoutMs").GetProperty("default").GetInt32(), imageStep.StepTimeoutMs);

        var waitStep = Assert.IsType<WaitStep>(flow.Steps[1]);
        Assert.Equal(wait.GetProperty("durationMs").GetProperty("default").GetInt32(), waitStep.DurationMs);
        Assert.Equal(wait.GetProperty("stepTimeoutMs").GetProperty("default").GetInt32(), waitStep.StepTimeoutMs);
    }

    [Fact]
    public void Schema_ranges_match_the_loader_limits()
    {
        JsonElement image = ImageProps(LoadSchema());

        Assert.Equal(FlowDefaults.MinThreshold, image.GetProperty("threshold").GetProperty("minimum").GetDouble());
        Assert.Equal(FlowDefaults.MaxThreshold, image.GetProperty("threshold").GetProperty("maximum").GetDouble());
        Assert.Equal(FlowDefaults.MinClickCount, image.GetProperty("clickCount").GetProperty("minimum").GetInt32());
        Assert.Equal(FlowDefaults.MaxClickCount, image.GetProperty("clickCount").GetProperty("maximum").GetInt32());
        Assert.Equal(1, image.GetProperty("searchTimeoutMs").GetProperty("minimum").GetInt32());
        Assert.Equal(1, image.GetProperty("stepTimeoutMs").GetProperty("minimum").GetInt32());
        Assert.Equal(1, WaitProps(LoadSchema()).GetProperty("durationMs").GetProperty("minimum").GetInt32());

        JsonElement wait = WaitProps(LoadSchema());
        foreach (JsonElement field in new[]
        {
            image.GetProperty("searchTimeoutMs"),
            image.GetProperty("stepTimeoutMs"),
            wait.GetProperty("durationMs"),
            wait.GetProperty("stepTimeoutMs"),
        })
        {
            Assert.Equal(int.MaxValue, field.GetProperty("maximum").GetInt32());
        }
    }

    [Fact]
    public void Schema_is_strict_and_pins_the_format_version()
    {
        JsonElement schema = LoadSchema();

        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(FlowFormat.CurrentVersion, schema.GetProperty("properties").GetProperty("formatVersion").GetProperty("const").GetInt32());
        Assert.False(schema.GetProperty("$defs").GetProperty("imageStep").GetProperty("additionalProperties").GetBoolean());
        Assert.False(schema.GetProperty("$defs").GetProperty("waitStep").GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(1, schema.GetProperty("properties").GetProperty("steps").GetProperty("minItems").GetInt32());
    }

    [Fact]
    public void Loader_accepts_every_step_field_the_schema_declares()
    {
        JsonElement schema = LoadSchema();

        foreach ((string def, string stepType) in new[] { ("imageStep", "image"), ("waitStep", "wait") })
        {
            foreach (JsonProperty field in schema.GetProperty("$defs").GetProperty(def).GetProperty("properties").EnumerateObject())
            {
                // Every field in the schema must be accepted by the loader (a rejected field would
                // report "unknown field").
                string value = field.Name switch
                {
                    "type" => $"\"{stepType}\"",
                    "image" => "\"a.png\"",
                    "threshold" => "0.5",
                    "optional" => "true",
                    "stepTimeoutMs" => "50000",
                    _ => "5",
                };
                var members = new List<string> { $"\"type\": \"{stepType}\"" };
                if (stepType == "image")
                {
                    members.Add("\"image\": \"a.png\"");
                }

                if (field.Name is not ("type" or "image"))
                {
                    members.Add($"\"{field.Name}\": {value}");
                }

                string stepJson = "{ " + string.Join(", ", members) + " }";

                var ex = Record.Exception(() => FlowLoader.Parse($$"""{ "formatVersion": 1, "steps": [ {{stepJson}} ] }"""));
                Assert.True(ex is null, $"{def}.{field.Name}: {ex?.Message}");
            }
        }
    }

    [Fact]
    public void Spec_documents_the_same_defaults()
    {
        string spec = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "docs", "spec.md"));
        string[] rows = spec.Split('\n').Where(l => l.StartsWith("| `", StringComparison.Ordinal)).ToArray();

        void AssertRow(string field, string defaultText) =>
            Assert.Contains(rows, r => r.StartsWith($"| `{field}` |", StringComparison.Ordinal) && r.Contains($"| `{defaultText}` |"));

        AssertRow("threshold", FlowDefaults.Threshold.ToString("0.0#", CultureInfo.InvariantCulture));
        AssertRow("searchTimeoutMs", FlowDefaults.SearchTimeoutMs.ToString(CultureInfo.InvariantCulture));
        AssertRow("optional", "false");
        AssertRow("clickCount", FlowDefaults.ClickCount.ToString(CultureInfo.InvariantCulture));
        AssertRow("durationMs", FlowDefaults.WaitDurationMs.ToString(CultureInfo.InvariantCulture));
        AssertRow("stepTimeoutMs", FlowDefaults.StepTimeoutMs.ToString(CultureInfo.InvariantCulture));
        Assert.Contains("integer from 1 to 10", spec);
        Assert.Contains($"integer from 1 to {int.MaxValue}", spec);
        Assert.Contains("2,147,483,647", spec);
        Assert.Contains("number from 0 to 1", spec);
    }
}
