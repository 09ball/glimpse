using Glimpse.Core.Flows;

namespace Glimpse.Tests.Flows;

public class FlowFileTests
{
    [Fact]
    public void Assets_resolve_relative_to_the_flow_file_not_the_working_directory()
    {
        using var dir = new TempDirectory();
        dir.WriteFile("flows/images/a.png");
        string flowPath = dir.WriteFile("flows/main.json", """
            { "formatVersion": 1, "steps": [ { "type": "image", "image": "images/a.png" } ] }
            """);

        Flow flow = FlowLoader.LoadFile(flowPath);

        Assert.Equal("images/a.png", Assert.IsType<ImageStep>(Assert.Single(flow.Steps)).Image);
    }

    [Fact]
    public void Missing_asset_is_reported_with_its_step_location()
    {
        using var dir = new TempDirectory();
        string flowPath = dir.WriteFile("main.json", """
            { "formatVersion": 1, "steps": [ { "type": "wait" }, { "type": "image", "image": "gone.png" } ] }
            """);

        var ex = Assert.Throws<FlowValidationException>(() => FlowLoader.LoadFile(flowPath));

        string error = Assert.Single(ex.Errors);
        Assert.StartsWith("steps[1].image 'gone.png'", error);
        Assert.Contains("does not exist", error);
    }

    [Fact]
    public void Every_missing_asset_is_reported()
    {
        using var dir = new TempDirectory();
        string flowPath = dir.WriteFile("main.json", """
            { "formatVersion": 1, "steps": [
              { "type": "image", "image": "one.png" }, { "type": "image", "image": "two.png" } ] }
            """);

        var ex = Assert.Throws<FlowValidationException>(() => FlowLoader.LoadFile(flowPath));

        Assert.Equal(2, ex.Errors.Count);
    }

    [Fact]
    public void Wait_only_flow_needs_no_assets()
    {
        using var dir = new TempDirectory();
        string flowPath = dir.WriteFile("main.json", """{ "formatVersion": 1, "steps": [ { "type": "wait" } ] }""");

        Assert.IsType<WaitStep>(Assert.Single(FlowLoader.LoadFile(flowPath).Steps));
    }

    [Fact]
    public void Traversal_in_a_flow_file_is_rejected_even_if_the_target_exists()
    {
        using var dir = new TempDirectory();
        dir.WriteFile("secret.png");
        string flowPath = dir.WriteFile("flows/main.json", """
            { "formatVersion": 1, "steps": [ { "type": "image", "image": "../secret.png" } ] }
            """);

        var ex = Assert.Throws<FlowValidationException>(() => FlowLoader.LoadFile(flowPath));

        Assert.Contains("'..'", Assert.Single(ex.Errors));
    }

    [Fact]
    public void Unreadable_flow_file_is_reported_as_a_validation_error()
    {
        using var dir = new TempDirectory();

        var ex = Assert.Throws<FlowValidationException>(() => FlowLoader.LoadFile(dir.Combine("nope.json")));

        Assert.Contains("cannot read flow file", Assert.Single(ex.Errors));
    }
}
