namespace BrutalEngine.Publish.Tests.Harness;

/// <summary>A finished child process: its exit code and what it wrote to standard output and standard error.</summary>
internal sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError)
{
    /// <summary>Standard output followed by standard error, for failure messages and log searches.</summary>
    public string Output => StandardOutput + StandardError;
}
