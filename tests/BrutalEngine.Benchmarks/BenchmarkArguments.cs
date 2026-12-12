using System;

namespace BrutalEngine.Benchmarks;

/// <summary>Builds the BenchmarkDotNet command line for a benchmark run.</summary>
internal static class BenchmarkArguments
{
    /// <summary>BenchmarkDotNet's option that runs every job in the current process.</summary>
    public const string InProcessOption = "--inProcess";

    private const string InProcessShortOption = "-i";

    /// <summary>
    /// Returns <paramref name="args"/> with <see cref="InProcessOption"/> appended, unless it already holds that option
    /// or its short form <c>-i</c> (in any case), which BenchmarkDotNet would reject as a repeated option.
    /// </summary>
    /// <param name="args">BenchmarkDotNet's options, without the <c>bench</c> command.</param>
    /// <returns>A new array; <paramref name="args"/> isn't changed.</returns>
    public static string[] ForInProcessRun(string[] args)
    {
        foreach (string arg in args)
        {
            if (string.Equals(arg, InProcessOption, StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, InProcessShortOption, StringComparison.OrdinalIgnoreCase))
            {
                return [.. args];
            }
        }

        return [.. args, InProcessOption];
    }
}
