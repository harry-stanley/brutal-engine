using System;
using System.Linq;
using BrutalEngine.Cook.Assets;
using Xunit;

namespace BrutalEngine.Cook.Tests.Assets;

public sealed class CookFindingsTests
{
    /// <summary>The list of docs/design/asset-pipeline.md, section 4, "One exit code per run", from its second entry on.</summary>
    private static readonly (CookFindings Finding, int Code)[] _inTheNotesOrder =
    [
        (CookFindings.MissingInput, 3),
        (CookFindings.CacheInUse, 8),
        (CookFindings.ToolFailure, 5),
        (CookFindings.Cancelled, 9),
        (CookFindings.OutputFailed, 4),
        (CookFindings.AssetErrors, 7),
        (CookFindings.LockedFindings, 6),
        (CookFindings.None, 0),
    ];

    [Fact]
    public void EveryCombination_HasItsCode()
    {
        foreach (int bits in Enumerable.Range(0, 128))
        {
            // A run without findings has all of None, so the last row fits when no other does.
            var findings = (CookFindings)bits;
            int code = _inTheNotesOrder.First(row => findings.HasFlag(row.Finding)).Code;

            Assert.Equal((findings, code), (findings, (int)findings.ToExitCode()));
        }
    }

    /// <summary>Scripts rely on the numbers.</summary>
    [Fact]
    public void ExitCodes_KeepTheirNumbers() => Assert.Equal(
        [
            ("Success", 0), ("CompileFailed", 2), ("InputNotFound", 3), ("OutputFailed", 4), ("ToolFailure", 5), ("CheckFailed", 6),
            ("AssetErrors", 7), ("CacheInUse", 8), ("Cancelled", 9), ("Usage", 64),
        ],
        Enum.GetValues<CookExitCode>().Select(c => (c.ToString(), (int)c)));
}
