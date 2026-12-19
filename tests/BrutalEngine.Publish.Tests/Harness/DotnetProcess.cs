using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace BrutalEngine.Publish.Tests.Harness;

/// <summary>Starts the dotnet CLI as a child process, bounded by a timeout and the test's cancellation token.</summary>
internal static class DotnetProcess
{
    /// <summary>
    /// Runs <c>dotnet</c> with <paramref name="arguments"/> from the repository root, so the SDK that global.json pins is
    /// the one that runs, and returns its exit code and output. A run that outlives <paramref name="timeout"/>, or a
    /// cancelled test, kills the whole process tree and fails the test.
    /// </summary>
    public static async Task<ProcessResult> RunAsync(IEnumerable<string> arguments, TimeSpan timeout)
    {
        ProcessStartInfo start = new("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Repository.Root,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // MSBuild starts no node or server that outlives the run (and keeps files in the scratch folder open).
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";

        using Process process = Process.Start(start)!;
        CancellationToken token = TestContext.Current.CancellationToken;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(token);
        Task<string> stderr = process.StandardError.ReadToEndAsync(token);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            // Wait for the killed tree to exit, so its files are closed before the scratch folder is deleted: a
            // sharing violation there (Windows) would otherwise hide this message.
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            token.ThrowIfCancellationRequested();
            Assert.Fail($"dotnet {string.Join(' ', start.ArgumentList)} didn't finish in {timeout}.");
        }

        return new ProcessResult(process.ExitCode, await stdout, await stderr);
    }
}
