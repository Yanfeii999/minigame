using System;
using System.Linq;
using System.Threading;
using MiniGameHub.Services;

namespace MiniGameHub;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--mcp", StringComparison.OrdinalIgnoreCase)))
        {
            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cts.Cancel();
            };
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
            };

            try
            {
                McpServerService.RunAsync(cts.Token).GetAwaiter().GetResult();
                return 0;
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[MCP Fatal] {ex}");
                return 1;
            }
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
