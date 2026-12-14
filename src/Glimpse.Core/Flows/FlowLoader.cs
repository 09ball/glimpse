using System.Text.Json;

namespace Glimpse.Core.Flows;

/// <summary>Loads, normalizes and validates flow files (format v1).</summary>
public static class FlowLoader
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        AllowDuplicateProperties = false,
    };

    private static readonly string[] TopLevelFields = ["formatVersion", "steps"];
    private static readonly string[] ImageFields =
        ["type", "image", "threshold", "searchTimeoutMs", "optional", "clickCount", "stepTimeoutMs"];
    private static readonly string[] WaitFields = ["type", "durationMs", "stepTimeoutMs"];

    /// <summary>
    /// Loads a flow file. Validates the JSON and, because the file's directory is known, every image
    /// asset path (see <see cref="FlowAssetPaths"/>).
    /// </summary>
    /// <exception cref="FlowValidationException">The flow is invalid.</exception>
    public static Flow LoadFile(string path)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new FlowValidationException([$"cannot read flow file '{path}': {e.Message}"]);
        }

        var errors = new List<string>();
        Flow? flow = ParseCore(json, errors);

        if (flow is not null)
        {
            string baseDirectory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            for (int i = 0; i < flow.Steps.Count; i++)
            {
                if (flow.Steps[i] is ImageStep image
                    && FlowAssetPaths.TryResolve(baseDirectory, image.Image, out string? error) is null)
                {
                    errors.Add($"steps[{i}].image '{image.Image}': {error}");
                }
            }
        }

        if (errors.Count > 0)
        {
            throw new FlowValidationException(errors);
        }

        return flow!;
    }

    /// <summary>Parses and normalizes flow JSON. Does not touch the file system, so asset paths are not checked.</summary>
    /// <exception cref="FlowValidationException">The flow is invalid.</exception>
    public static Flow Parse(string json)
    {
        var errors = new List<string>();
        Flow? flow = ParseCore(json, errors);
        if (errors.Count > 0)
        {
            throw new FlowValidationException(errors);
        }

        return flow!;
    }

    private static Flow? ParseCore(string json, List<string> errors)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException e)
        {
            errors.Add($"invalid JSON: {e.Message}");
            return null;
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add("flow must be a JSON object");
                return null;
            }

            // Version first: an unsupported version may have a different shape, so stop there.
            if (!root.TryGetProperty("formatVersion", out JsonElement versionElement))
            {
                errors.Add("formatVersion is required");
                return null;
            }

            if (versionElement.ValueKind != JsonValueKind.Number || !versionElement.TryGetInt32(out int version))
            {
                errors.Add("formatVersion must be an integer");
                return null;
            }

            if (version != FlowFormat.CurrentVersion)
            {
                errors.Add($"unsupported formatVersion {version}; this build supports {FlowFormat.CurrentVersion}");
                return null;
            }

            int before = errors.Count;
            RejectUnknown(root, TopLevelFields, "", errors);

            var steps = new List<FlowStep>();
            if (!root.TryGetProperty("steps", out JsonElement stepsElement))
            {
                errors.Add("steps is required");
            }
            else if (stepsElement.ValueKind != JsonValueKind.Array)
            {
                errors.Add("steps must be an array");
            }
            else if (stepsElement.GetArrayLength() == 0)
            {
                errors.Add("steps must contain at least one step");
            }
            else
            {
                int index = 0;
                foreach (JsonElement stepElement in stepsElement.EnumerateArray())
                {
                    FlowStep? step = ParseStep(stepElement, $"steps[{index}]", errors);
                    if (step is not null)
                    {
                        steps.Add(step);
                    }

                    index++;
                }
            }

            return errors.Count == before ? new Flow(version, steps) : null;
        }
    }

    private static FlowStep? ParseStep(JsonElement element, string path, List<string> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"{path} must be an object");
            return null;
        }

        if (!element.TryGetProperty("type", out JsonElement typeElement))
        {
            errors.Add($"{path}.type is required (\"image\" or \"wait\")");
            return null;
        }

        string? type = typeElement.ValueKind == JsonValueKind.String ? typeElement.GetString() : null;
        int before = errors.Count;

        switch (type)
        {
            case "image":
                {
                    RejectUnknown(element, ImageFields, path, errors);

                    string? image = null;
                    if (!element.TryGetProperty("image", out JsonElement imageElement))
                    {
                        errors.Add($"{path}.image is required");
                    }
                    else if (imageElement.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(imageElement.GetString()))
                    {
                        errors.Add($"{path}.image must be a non-empty string");
                    }
                    else
                    {
                        image = imageElement.GetString();
                        string? syntaxError = FlowAssetPaths.ValidateSyntax(image);
                        if (syntaxError is not null)
                        {
                            errors.Add($"{path}.image '{image}': {syntaxError}");
                        }
                    }

                    double? threshold = ReadThreshold(element, path, errors);
                    int? searchTimeout = ReadInt(element, "searchTimeoutMs", path, 1, int.MaxValue, FlowDefaults.SearchTimeoutMs, errors);
                    bool? optional = ReadBool(element, "optional", path, FlowDefaults.Optional, errors);
                    int? clickCount = ReadInt(element, "clickCount", path, FlowDefaults.MinClickCount, FlowDefaults.MaxClickCount, FlowDefaults.ClickCount, errors);
                    int? stepTimeout = ReadInt(element, "stepTimeoutMs", path, 1, int.MaxValue, FlowDefaults.StepTimeoutMs, errors);

                    if (searchTimeout > stepTimeout)
                    {
                        errors.Add($"{path}.searchTimeoutMs ({searchTimeout}) must not exceed stepTimeoutMs ({stepTimeout})");
                    }

                    return errors.Count == before
                        ? new ImageStep(image!, threshold!.Value, searchTimeout!.Value, optional!.Value, clickCount!.Value, stepTimeout!.Value)
                        : null;
                }

            case "wait":
                {
                    RejectUnknown(element, WaitFields, path, errors);

                    int? duration = ReadInt(element, "durationMs", path, 1, int.MaxValue, FlowDefaults.WaitDurationMs, errors);
                    int? stepTimeout = ReadInt(element, "stepTimeoutMs", path, 1, int.MaxValue, FlowDefaults.StepTimeoutMs, errors);

                    if (duration > stepTimeout)
                    {
                        errors.Add($"{path}.durationMs ({duration}) must not exceed stepTimeoutMs ({stepTimeout})");
                    }

                    return errors.Count == before ? new WaitStep(duration!.Value, stepTimeout!.Value) : null;
                }

            default:
                errors.Add($"{path}.type must be \"image\" or \"wait\"");
                return null;
        }
    }

    private static void RejectUnknown(JsonElement element, string[] allowed, string path, List<string> errors)
    {
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (Array.IndexOf(allowed, property.Name) < 0)
            {
                string location = path.Length == 0 ? property.Name : $"{path}.{property.Name}";
                errors.Add($"unknown field {location}");
            }
        }
    }

    private static double? ReadThreshold(JsonElement element, string path, List<string> errors)
    {
        if (!element.TryGetProperty("threshold", out JsonElement value))
        {
            return FlowDefaults.Threshold;
        }

        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetDouble(out double threshold)
            || double.IsNaN(threshold)
            || threshold < FlowDefaults.MinThreshold
            || threshold > FlowDefaults.MaxThreshold)
        {
            errors.Add($"{path}.threshold must be a number from 0 to 1");
            return null;
        }

        return threshold;
    }

    private static int? ReadInt(JsonElement element, string name, string path, int min, int max, int defaultValue, List<string> errors)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return defaultValue;
        }

        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number) || number < min || number > max)
        {
            string range = max == int.MaxValue ? $"at least {min}" : $"from {min} to {max}";
            errors.Add($"{path}.{name} must be an integer {range}");
            return null;
        }

        return number;
    }

    private static bool? ReadBool(JsonElement element, string name, string path, bool defaultValue, List<string> errors)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return defaultValue;
        }

        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            errors.Add($"{path}.{name} must be true or false");
            return null;
        }

        return value.GetBoolean();
    }
}
