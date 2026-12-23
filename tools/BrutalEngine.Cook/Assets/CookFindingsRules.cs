namespace BrutalEngine.Cook.Assets;

/// <summary>Turns what a run found into its one exit code (docs/design/asset-pipeline.md, section 4).</summary>
internal static class CookFindingsRules
{
    /// <summary>Gets the exit code of a run.</summary>
    /// <param name="findings">Everything the run found.</param>
    /// <returns>
    /// The code of the first of these that is among them: a missing input, a cache in use, a failure of the tool, a
    /// cancelled run, an output that wasn't written, an asset error, a finding of <c>--locked</c>. Otherwise
    /// <see cref="CookExitCode.Success"/>. So <see cref="CookExitCode.CheckFailed"/> means that the findings of
    /// <c>--locked</c> are all that is wrong. A usage error isn't a finding: it ends the run before it starts.
    /// </returns>
    public static CookExitCode ToExitCode(this CookFindings findings) =>
        Has(findings, CookFindings.MissingInput) ? CookExitCode.InputNotFound
        : Has(findings, CookFindings.CacheInUse) ? CookExitCode.CacheInUse
        : Has(findings, CookFindings.ToolFailure) ? CookExitCode.ToolFailure
        : Has(findings, CookFindings.Cancelled) ? CookExitCode.Cancelled
        : Has(findings, CookFindings.OutputFailed) ? CookExitCode.OutputFailed
        : Has(findings, CookFindings.AssetErrors) ? CookExitCode.AssetErrors
        : Has(findings, CookFindings.LockedFindings) ? CookExitCode.CheckFailed
        : CookExitCode.Success;

    private static bool Has(CookFindings findings, CookFindings one) => (findings & one) != 0;
}
