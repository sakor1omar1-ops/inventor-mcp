using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InventorMcp;

/// <summary>
/// Registers (or removes) this server in Claude Desktop and Claude Code.
/// Claude Desktop reads claude_desktop_config.json from different folders depending on how it was installed:
/// %APPDATA%\Claude (classic installer), a virtualized copy under %LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude
/// (Microsoft Store / MSIX), or %LOCALAPPDATA%\Claude-Data on newer builds. Editing the wrong one fails silently, so we
/// update every one that exists, after a backup.
/// </summary>
public static class Install
{
    public const string Name = "inventor";
    const string Config = "claude_desktop_config.json";

    public static List<string> DesktopConfigs(string? local, string? roaming)
    {
        var folders = new List<string>();
        if (!string.IsNullOrEmpty(local))
        {
            var packages = Path.Combine(local, "Packages");
            if (Directory.Exists(packages))
                foreach (var pattern in new[] { "Claude_*", "AnthropicPBC.Claude_*" })
                    foreach (var pkg in Directory.GetDirectories(packages, pattern).Order())
                    {
                        var dir = Path.Combine(pkg, "LocalCache", "Roaming", "Claude");
                        if (Directory.Exists(dir)) folders.Add(dir);
                    }
            foreach (var root in new[] { "Claude-Data", "Claude-3p" })   // newer builds: only where a config already exists
            {
                var dir = Path.Combine(local, root);
                if (!Directory.Exists(dir)) continue;
                if (File.Exists(Path.Combine(dir, Config))) folders.Add(dir);
                folders.AddRange(Directory.GetDirectories(dir).Order().Where(d => File.Exists(Path.Combine(d, Config))));
            }
        }
        if (!string.IsNullOrEmpty(roaming) && Directory.Exists(Path.Combine(roaming, "Claude")))
            folders.Add(Path.Combine(roaming, "Claude"));
        return folders.Distinct().Select(f => Path.Combine(f, Config)).ToList();
    }

    public static JsonObject Entry() => new() { ["command"] = Environment.ProcessPath, ["args"] = new JsonArray() };

    /// <summary>Add or replace (entry given) or remove (entry null) one server, leaving everything else alone.</summary>
    public static string UpdateConfig(string path, JsonObject? entry, string name = Name)
    {
        var root = new JsonObject();
        if (File.Exists(path) && File.ReadAllText(path).Trim().TrimStart('﻿') is { Length: > 0 } text)
        {
            try
            {
                if (JsonNode.Parse(text) is not JsonObject parsed) return $"SKIPPED {path}: unexpected content";
                root = parsed;
            }
            catch (JsonException e) { return $"SKIPPED {path}: it is not valid JSON ({e.Message}); fix or delete it, then run install again"; }
            File.Copy(path, $"{path}.bak-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true);
        }
        if (root["mcpServers"] is not JsonObject servers) root["mcpServers"] = servers = new JsonObject();
        if (entry is null)
        {
            if (!servers.Remove(name)) return $"nothing to remove in {path}";
        }
        else servers[name] = entry.DeepClone();
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");  // no BOM: Claude rejects one
        return $"{(entry is null ? "removed from" : "registered in")} {path}";
    }

    static string ClaudeCode(bool remove)
    {
        string? Run(params string[] args)
        {
            try
            {
                var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd.exe" : "claude")
                    { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                if (OperatingSystem.IsWindows()) { start.ArgumentList.Add("/c"); start.ArgumentList.Add("claude"); }
                foreach (var a in args) start.ArgumentList.Add(a);
                using var p = Process.Start(start)!;
                var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit(60_000);
                return p.ExitCode == 0 ? null : output.Trim();
            }
            catch (Exception e) { return $"__missing__ {e.Message}"; }
        }

        var probe = Run("--version");
        if (probe is not null)
            return "Claude Code CLI not found (fine if you only use the Claude Desktop app). To add it later:\n" +
                   $"  claude mcp add --scope user {Name} -- \"{Environment.ProcessPath}\"";
        Run("mcp", "remove", "--scope", "user", Name);   // ignore "not found"
        if (remove) return "removed from Claude Code (user scope)";
        var error = Run("mcp", "add", "--scope", "user", Name, "--", Environment.ProcessPath!);
        return error is null ? "registered in Claude Code (user scope)" : $"Claude Code refused: {error[..Math.Min(error.Length, 300)]}";
    }

    public static int Run(bool uninstall)
    {
        var entry = uninstall ? null : Entry();
        var configs = DesktopConfigs(Environment.GetEnvironmentVariable("LOCALAPPDATA"), Environment.GetEnvironmentVariable("APPDATA"));
        foreach (var path in configs) Console.WriteLine(UpdateConfig(path, entry));
        if (configs.Count == 0)
            Console.WriteLine("Claude Desktop config folder not found. If you install Claude Desktop later, run this again.\n" +
                              "Manual entry for claude_desktop_config.json (Settings > Developer > Edit Config):\n" +
                              new JsonObject { ["mcpServers"] = new JsonObject { [Name] = Entry() } }
                                  .ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(ClaudeCode(uninstall));
        if (!uninstall)
            Console.WriteLine("\nNext: quit Claude Desktop completely (tray icon > Quit), start it again, open Inventor,\n" +
                              "and ask Claude: \"Run the Inventor self-test.\"");
        return 0;
    }
}
