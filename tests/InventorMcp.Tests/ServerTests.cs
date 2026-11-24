// The MCP surface end to end over real stdio, the installer's config merge, and the real entry point without Inventor.
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace InventorMcp.Tests;

public class ServerTests
{
    // tests/InventorMcp.Tests/bin/<Configuration>/net8.0/ -> tests/
    static readonly string Config = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)).Parent!.Name;
    static readonly string Tests = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
    static readonly string FakeHost = Path.Combine(Tests, "FakeHost", "bin", Config, "net8.0", "FakeHost.dll");
    static readonly string RealServer = Path.Combine(AppContext.BaseDirectory, "inventor-mcp.dll");

    static Task<McpClient> Connect(string dll) => McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
    {
        Name = "inventor", Command = "dotnet", Arguments = [dll],
    }));

    static async Task<(CallToolResult Result, string Text)> Call(McpClient client, string name, Dictionary<string, object?>? args = null)
    {
        var result = await client.CallToolAsync(name, args ?? []);
        return (result, string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
    }

    static JsonNode Json(string text) => JsonNode.Parse(text)!;

    [Fact]
    public async Task ToolsAreListedWithDescriptionsAndHints()
    {
        await using var client = await Connect(FakeHost);
        var tools = (await client.ListToolsAsync()).Select(t => t.ProtocolTool).ToList();
        Assert.Equal(18, tools.Count);
        Assert.All(tools, t =>
        {
            Assert.StartsWith("inventor_", t.Name);
            Assert.True(t.Description!.Length > 60, t.Name);
            Assert.False(string.IsNullOrEmpty(t.Annotations?.Title ?? t.Title), t.Name);
        });
        var hints = tools.ToDictionary(t => t.Name, t => t.Annotations!);
        Assert.True(hints["inventor_selection"].ReadOnlyHint);
        Assert.False(hints["inventor_sketch_feature"].ReadOnlyHint);
        Assert.True(hints["inventor_run_csharp"].DestructiveHint);
        Assert.True(hints["inventor_save"].DestructiveHint);
        var props = tools.First(t => t.Name == "inventor_topology").InputSchema.GetProperty("properties");
        Assert.True(props.TryGetProperty("of_face", out _), "parameter names stay snake_case on the wire");
        var size = tools.Sum(t => t.InputSchema.GetRawText().Length + t.Description!.Length);
        Assert.True(size < 40_000, $"tool definitions weigh {size} characters; keep the model's context for the work");
    }

    [Fact]
    public async Task ModelingConversationOverStdio()
    {
        await using var client = await Connect(FakeHost);
        var (_, text) = await Call(client, "inventor_status");
        Assert.Null(Json(text)["active_document"]);

        (_, text) = await Call(client, "inventor_new_part");
        Assert.Equal("Part1", (string)Json(text)["document"]!);

        (_, text) = await Call(client, "inventor_sketch_feature", new()
        {
            ["on"] = "XY", ["operation"] = "join", ["depth_mm"] = 20,
            ["shapes"] = new[] { new { type = "rectangle", width = 100, height = 60 } },
        });
        Assert.Equal(120000.0, (double)Json(text)["volume_mm3"]!["change"]!);

        (_, text) = await Call(client, "inventor_topology", new() { ["normal"] = "+Z" });
        var top = (string)Json(text)["faces"]![0]!["ref"]!;

        // some clients send nested arguments as JSON text; that must work too
        (_, text) = await Call(client, "inventor_sketch_feature", new()
        {
            ["on"] = top, ["operation"] = "cut", ["depth_mm"] = "through_all",
            ["shapes"] = JsonSerializer.Serialize(new[] { new { type = "slot", length = 40, width = 10 } }),
        });
        var cut = Json(text);
        Assert.True((double)cut["volume_mm3"]!["change"]! < -7000);
        var face = (string)cut["face_ref"]!;

        (_, text) = await Call(client, "inventor_hole", new()
        {
            ["on"] = face, ["positions"] = new[] { new[] { -40.0, 20 }, new[] { 40.0, 20 } }, ["thread"] = "M8x1.25", ["depth_mm"] = 12,
        });
        Assert.Equal(2, (int)Json(text)["holes"]!);

        var (shot, _) = await Call(client, "inventor_screenshot");
        Assert.IsType<TextContentBlock>(shot.Content[0]);
        Assert.Equal("image/png", Assert.IsType<ImageContentBlock>(shot.Content[1]).MimeType);

        (_, text) = await Call(client, "inventor_run_csharp", new()
        {
            ["code"] = "var names = new List<string>(); foreach (var f in items(cd.Features)) names.Add((string)f.Name); return names;",
            ["read_only"] = true,
        });
        Assert.Equal(["Extrusion1", "Extrusion2", "Hole1"], Json(text)["result"]!.AsArray().Select(n => (string)n!));

        (_, text) = await Call(client, "inventor_guide");
        Assert.Contains("inventor_run_csharp", text);

        (_, text) = await Call(client, "inventor_set_parameters", new() { ["values"] = new Dictionary<string, object> { ["Nope"] = 3 } });
        Assert.Contains("no parameter 'Nope'", text);

        // failures come back as readable tool errors, not protocol crashes
        var (result, err) = await Call(client, "inventor_sketch_feature", new()
        {
            ["on"] = top, ["operation"] = "cut", ["depth_mm"] = 5, ["shapes"] = new[] { new { type = "circle", diameter = 5 } },
        });
        Assert.True(result.IsError);
        Assert.Contains("stale", err);
        (result, err) = await Call(client, "inventor_sketch_feature", new()
        {
            ["on"] = "XY", ["operation"] = "cut", ["depth_mm"] = 5, ["shapes"] = new[] { new { type = "star" } },
        });
        Assert.True(result.IsError);
        Assert.Contains("unknown shape type 'star'", err);
        (result, err) = await Call(client, "inventor_run_csharp", new() { ["code"] = "throw new Exception(\"nope\");" });
        Assert.True(result.IsError);
        Assert.Contains("rolled back", err);
        Assert.Contains("Exception: nope", err);
        Assert.Contains("at line 1: throw new Exception", err);

        (_, text) = await Call(client, "inventor_undo");
        Assert.Equal(1, (int)Json(text)["undone_steps"]!);
        (_, text) = await Call(client, "inventor_inspect");
        Assert.Equal(["Extrusion1", "Extrusion2"], Json(text)["features"]!.AsArray().Select(f => (string)f!["name"]!));
    }

    [Fact]
    public async Task SelfTestToolOverStdio()
    {
        await using var client = await Connect(FakeHost);
        var (_, text) = await Call(client, "inventor_selftest");
        var report = Json(text);
        Assert.True((int)report["failed"]! == 0, text);
        Assert.Equal(19, (int)report["passed"]!);
    }

    [Fact]
    public async Task RealServerWithoutInventorFailsPolitely()
    {
        await using var client = await Connect(RealServer);
        Assert.Equal(18, (await client.ListToolsAsync()).Count);
        var (result, text) = await Call(client, "inventor_status");
        Assert.True(result.IsError);
        Assert.Matches("must run on Windows|not installed|not running", text);   // Linux, or a Windows CI machine without Inventor
    }

    // ----------------------------------------------------------------------------- installer

    [Fact]
    public void InstallUpdatesEveryConfigClaudeDesktopMightRead()
    {
        var tmp = Directory.CreateTempSubdirectory("inventor-mcp-install-").FullName;
        try
        {
            var local = Path.Combine(tmp, "Local");
            var roaming = Path.Combine(tmp, "Roaming");
            var msix = Path.Combine(local, "Packages", "Claude_pzs8sxrjxfjjc", "LocalCache", "Roaming", "Claude");
            var classic = Path.Combine(roaming, "Claude");
            Directory.CreateDirectory(msix);
            Directory.CreateDirectory(classic);
            File.WriteAllText(Path.Combine(msix, "claude_desktop_config.json"),
                "\uFEFF{\"preferences\": {\"sidebarMode\": \"chat\"}, \"mcpServers\": {\"other\": {\"command\": \"x\"}}}");
            var configs = Install.DesktopConfigs(local, roaming);
            Assert.Equal([Path.Combine(msix, "claude_desktop_config.json"), Path.Combine(classic, "claude_desktop_config.json")], configs);

            var entry = new JsonObject { ["command"] = @"C:\Tools\inventor-mcp\inventor-mcp.exe", ["args"] = new JsonArray() };
            foreach (var path in configs) Assert.StartsWith("registered in", Install.UpdateConfig(path, entry));
            var bytes = File.ReadAllBytes(configs[0]);
            Assert.NotEqual(0xEF, bytes[0]);   // no BOM
            var merged = JsonNode.Parse(bytes)!;
            Assert.Equal("chat", (string)merged["preferences"]!["sidebarMode"]!);
            Assert.Equal("x", (string)merged["mcpServers"]!["other"]!["command"]!);
            Assert.Equal(@"C:\Tools\inventor-mcp\inventor-mcp.exe", (string)merged["mcpServers"]!["inventor"]!["command"]!);
            Assert.Single(Directory.GetFiles(msix, "*.bak-*"));   // the previous config is backed up
            Assert.NotNull(JsonNode.Parse(File.ReadAllText(configs[1]))!["mcpServers"]!["inventor"]);

            Assert.StartsWith("removed from", Install.UpdateConfig(configs[0], null));
            Assert.Null(JsonNode.Parse(File.ReadAllText(configs[0]))!["mcpServers"]!["inventor"]);
            Assert.StartsWith("nothing to remove", Install.UpdateConfig(configs[0], null));

            File.WriteAllText(configs[1], "{ not json");
            Assert.StartsWith("SKIPPED", Install.UpdateConfig(configs[1], entry));
            Assert.Equal("{ not json", File.ReadAllText(configs[1]));   // a file we cannot parse is left untouched
            Assert.Empty(Install.DesktopConfigs(Path.Combine(tmp, "none"), Path.Combine(tmp, "none")));
        }
        finally { Directory.Delete(tmp, true); }
    }
}

public class GuideTests
{
    /// <summary>Claude copies these; each paragraph of each C# block must compile as a script.</summary>
    [Fact]
    public void EveryCSharpSnippetInTheGuideCompiles()
    {
        var text = Guidebook.Text;
        var blocks = text.Split("```csharp").Skip(1).Select(b => b[..b.IndexOf("```")]).ToList();
        Assert.NotEmpty(blocks);
        var paragraphs = blocks.SelectMany(b => b.Split("\n\n")).Where(p => p.Trim().Length > 0).ToList();
        Assert.True(paragraphs.Count >= 6);
        foreach (var paragraph in paragraphs)
        {
            try { Script.Compile(paragraph); }
            catch (InventorError e) { Assert.Fail($"{e.Message}\n---\n{paragraph}"); }
        }
    }
}
