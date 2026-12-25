using System.Diagnostics;
using Xunit;

namespace TypeWhisper.Linux.Tests;

/// <summary>Runs the built <c>typewhisper</c> client commands as desktop shortcuts do.</summary>
public sealed class ClientCommandProcessTests : IDisposable
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private readonly string _root = Directory.CreateTempSubdirectory("tw-client-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("status")]
    [InlineData("record", "toggle")]
    public async Task WithoutARunningApp_PrintsOnlyTheErrorAndLeavesTheAppFilesAlone(params string[] arguments)
    {
        var bootLog = Path.Join(_root, "data", "TypeWhisper", "Logs", "boot.log");
        Directory.CreateDirectory(Path.GetDirectoryName(bootLog)!);
        await File.WriteAllTextAsync(bootLog, "running app's trace");

        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment =
            {
                ["HOME"] = _root,
                ["XDG_DATA_HOME"] = Path.Join(_root, "data"),
                ["XDG_CONFIG_HOME"] = Path.Join(_root, "config"),
                ["XDG_STATE_HOME"] = Path.Join(_root, "state"),
                ["XDG_RUNTIME_DIR"] = _root,
            },
        };
        startInfo.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        using var timeout = new CancellationTokenSource(s_timeout);
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);

        Assert.Equal(2, process.ExitCode);
        Assert.Contains("not running", await error);
        // Scripts parse stdout as one JSON reply.
        Assert.Empty(await output);
        Assert.Equal("running app's trace", await File.ReadAllTextAsync(bootLog));
    }
}
