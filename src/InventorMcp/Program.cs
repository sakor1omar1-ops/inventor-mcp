using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace InventorMcp;

public static class Program
{
    const string Usage = """
        usage: inventor-mcp [command]

          serve      run the MCP server on stdio (default; this is what Claude starts)
          install    register this exe in Claude Desktop and Claude Code
          uninstall  remove those registrations
          selftest   check the bridge against the running Inventor (scratch documents, nothing saved)
          status     print what Inventor reports right now
          version    print the version
        """;

    public static async Task<int> Main(string[] args)
    {
        // Claude starts us with stdin redirected. A person double-clicking the exe gets a menu instead.
        var command = args.FirstOrDefault() ?? (Console.IsInputRedirected ? "serve" : Menu());
        switch (command)
        {
            case "serve":
                await Serve();
                return 0;
            case "install" or "uninstall":
                return Pause(Install.Run(uninstall: command == "uninstall"));
            case "status" or "selftest":
                try
                {
                    var session = new Session();
                    if (command == "status")
                    {
                        Console.WriteLine(JsonSerializer.Serialize(session.Run(Ops.Status), new JsonSerializerOptions { WriteIndented = true }));
                        return 0;
                    }
                    return Pause(PrintReport(session.Run(SelfTests.RunAll, 900)));
                }
                catch (InventorError e)
                {
                    Console.WriteLine($"ERROR: {e.Message}");
                    return Pause(2);
                }
            case "quit":
                return 0;
            case "version" or "--version":
                Console.WriteLine(typeof(Program).Assembly.GetName().Version?.ToString(3));
                return 0;
            default:
                Console.WriteLine(Usage);
                return command is "help" or "-h" or "--help" ? 0 : 2;
        }
    }

    static bool interactive;

    static string Menu()
    {
        interactive = true;
        Console.WriteLine($"Inventor MCP {typeof(Program).Assembly.GetName().Version?.ToString(3)}: lets Claude work in Autodesk Inventor.\n");
        Console.WriteLine("  1  Install: register this program with Claude Desktop and Claude Code");
        Console.WriteLine("  2  Self-test: check it against the running Inventor (scratch files, nothing saved)");
        Console.WriteLine("  3  Uninstall: remove the registrations");
        Console.Write("\nChoose 1, 2 or 3 (anything else quits): ");
        return Console.ReadLine()?.Trim() switch { "1" => "install", "2" => "selftest", "3" => "uninstall", _ => "quit" };
    }

    static int Pause(int code)
    {
        if (!interactive) return code;
        Console.Write("\nPress Enter to close.");
        Console.ReadLine();
        return code;
    }

    static int PrintReport(Obj report)
    {
        foreach (var step in (List<Obj>)report["steps"]!)
        {
            var ok = (bool)step["ok"]!;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {step["step"]}" +
                              (ok && step.GetValueOrDefault("detail") is { } d ? $"  ->  {d}" : "") +
                              (ok ? "" : $"\n      {step["error"]}"));
        }
        Console.WriteLine($"\n{report["passed"]} passed, {report["failed"]} failed. {report["summary"]}");
        return (int)report["failed"]! == 0 ? 0 : 1;
    }

    public static async Task Serve(Session? session = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);   // stdout carries the protocol
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton(session ?? new Session());
        builder.Services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "inventor", Version = typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0" };
                o.ServerInstructions = Tools.Instructions;
            })
            .WithStdioServerTransport()
            .WithTools<Tools>();
        await builder.Build().RunAsync();
    }
}
