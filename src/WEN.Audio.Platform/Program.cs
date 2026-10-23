using WEN.Audio.Platform;
using WEN.Audio.Storage;

namespace WEN.Audio.Platform;

/// <summary>Host 入口：dotnet WEN.Audio.Platform.Host.dll [--data-dir=...] [--idle-minutes=5] [--verbose]</summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        var dataDir = GetArg(args, "--data-dir");
        var idleMinutes = int.TryParse(GetArg(args, "--idle-minutes"), out var idle) ? idle : 5;
        var verbose = args.Contains("--verbose");

        var options = new HostOptions
        {
            DataDirectory = dataDir,
            IdleMinutes = idleMinutes,
            VerboseLog = verbose,
        };

        await using var host = new HostApplication(options);
        if (!host.AcquiredInstance)
        {
            Console.Error.WriteLine("[Host] Another instance is already running. Exiting.");
            return 0;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            await host.RunAsync(cts.Token);
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Host] fatal: {ex}");
            return 1;
        }
    }

    private static string? GetArg(string[] args, string name)
    {
        var prefix = name + "=";
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return args[i].Substring(prefix.Length);
            }

            // 支持 "--flag value"（空格分隔）形式
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1];
            }
        }

        return null;
    }
}
