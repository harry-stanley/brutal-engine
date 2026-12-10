using System;
using System.Collections.Generic;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Graphics.Conformance;

/// <summary>
/// The harness's own rules (docs/design/graphics.md section 15): each row breaks one rule inside a nested
/// <see cref="ConformanceFixture.Run"/> and asserts that run fails, naming the rule. The outer test makes no device, so
/// the deliberate messages stay in the nested fixture's instance and log.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class ConformanceFixtureTests
{
    [Fact]
    public void CleanDevice_Passes() => ConformanceFixture.Run(static fixture => Assert.Equal(0, fixture.Device.Statistics.LiveObjects));

    [Fact]
    public void UnlistedValidationMessage_FailsTest()
    {
        ConformanceViolationException violation = Assert.Throws<ConformanceViolationException>(
            static () => ConformanceFixture.Run(static fixture => CanaryTests.Inject(fixture.Device)));

        Assert.Contains(violation.Violations, static line => line.EndsWith(" validation errors and 0 validation warnings.", StringComparison.Ordinal) && !line.Contains(": 0 validation errors", StringComparison.Ordinal));
        Assert.Contains(violation.Violations, static line => line.StartsWith($"validation message (Error {ValidationGuard.ValidationCategory})", StringComparison.Ordinal));
    }

    [Fact]
    public void UnlistedValidationWarning_FailsTest()
    {
        // The backend logs every warning the layer reports here, at Warning, as its sink does.
        ConformanceViolationException violation = Assert.Throws<ConformanceViolationException>(static () => ConformanceFixture.Run(static fixture =>
        {
            _ = fixture.Device;
            fixture.Logger.CreateCategory(ValidationGuard.ValidationCategory).Warning($"sample validation warning");
        }));

        Assert.Equal($"validation message (Warning {ValidationGuard.ValidationCategory}): sample validation warning", Assert.Single(violation.Violations));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public void Counters_NotZero_AreAViolation(long errors, long warnings)
    {
        var violations = new List<string>();

        ValidationGuard.CheckCounters("device", new GraphicsStatistics(0, 0, 0, 0, errors, warnings), violations);

        Assert.Equal($"device: {errors} validation errors and {warnings} validation warnings.", Assert.Single(violations));
    }

    [Fact]
    public void ErrorLoggedOutsideValidation_FailsTest()
    {
        ConformanceViolationException violation = Assert.Throws<ConformanceViolationException>(
            static () => ConformanceFixture.Run(static fixture => fixture.Logger.CreateCategory("Graphics").Error($"sample error")));

        Assert.Equal("error logged (Error Graphics): sample error", Assert.Single(violation.Violations));
    }

    [Fact]
    public void WarningOutsideValidation_Passes() =>
        ConformanceFixture.Run(static fixture => fixture.Logger.CreateCategory("Graphics").Warning($"an upload didn't fit the ring"));

    [Fact]
    public void DroppedLogRecords_FailsTest()
    {
        ConformanceViolationException violation = Assert.Throws<ConformanceViolationException>(static () => ConformanceFixture.Run(static fixture =>
        {
            LogCategory category = fixture.Logger.CreateCategory("Graphics");
            for (int i = 0; i <= ConformanceFixture.LogCapacity; i++)
            {
                category.Information($"record {i}");
            }
        }));

        // The records past the capacity, plus whatever the backend logged.
        Assert.Matches("^the log sink dropped [1-9][0-9]* records", Assert.Single(violation.Violations));
    }

    [Fact]
    public void LeakedHandle_FailsTest()
    {
        ConformanceViolationException violation = Assert.Throws<ConformanceViolationException>(static () => ConformanceFixture.Run(static fixture =>
            _ = fixture.Device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.CopyDestination, DebugName = "leaked buffer" }).Value));

        Assert.Contains(violation.Violations, static line => line.EndsWith("GPU objects leaked: Buffer 'leaked buffer'", StringComparison.Ordinal));
    }

    [Fact]
    public void LeakedHandleOfADisposedDevice_FailsTest()
    {
        ConformanceViolationException violation = Assert.Throws<ConformanceViolationException>(static () => ConformanceFixture.Run(static fixture =>
        {
            GraphicsDevice device = fixture.Device;
            _ = device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.CopyDestination, DebugName = "leaked buffer" }).Value;
            device.Dispose();
        }));

        Assert.Equal("error logged (Error Graphics): Leak: Buffer 'leaked buffer' was still alive when the device was disposed.", Assert.Single(violation.Violations));
    }

    [Fact]
    public unsafe void LeakedAllocation_FailsTest()
    {
        TrackingAllocator? allocator = null;
        nint leaked = 0;
        try
        {
            ConformanceViolationException violation = Assert.Throws<ConformanceViolationException>(() => ConformanceFixture.Run(fixture =>
            {
                allocator = fixture.Allocator;
                leaked = (nint)allocator.Allocate(64, 16);
            }));

            Assert.StartsWith("allocator leak: ", Assert.Single(violation.Violations), StringComparison.Ordinal);
        }
        finally
        {
            // Sound: the block came from this allocator and nothing else freed it.
            allocator?.Free((void*)leaked);
        }
    }

    [Fact]
    public void FailingTestThatAlsoLeaks_ReportsBoth()
    {
        AggregateException failure = Assert.Throws<AggregateException>(static () => ConformanceFixture.Run(static fixture =>
        {
            _ = fixture.Device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.CopyDestination, DebugName = "leaked buffer" }).Value;
            throw new InvalidOperationException("the test failed");
        }));

        Assert.Equal(2, failure.InnerExceptions.Count);
        Assert.Equal("the test failed", Assert.IsType<InvalidOperationException>(failure.InnerExceptions[0]).Message);
        Assert.IsType<ConformanceViolationException>(failure.InnerExceptions[1]);
    }

    [Fact]
    public void FailingTestThatBreaksNoRule_ThrowsItsOwnException()
    {
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(static () => ConformanceFixture.Run(static fixture =>
        {
            _ = fixture.Device;
            throw new InvalidOperationException("the test failed");
        }));

        Assert.Equal("the test failed", failure.Message);
    }

    [Fact]
    public void CreateDevice_WithoutValidation_Throws() => ConformanceFixture.Run(static fixture =>
        Assert.Throws<ArgumentException>(() => fixture.CreateDevice(fixture.Options with { Validation = false })));

    [Fact]
    public void CreateDevice_OnAnotherAllocator_Throws() => ConformanceFixture.Run(static fixture =>
        Assert.Throws<ArgumentException>(() => fixture.CreateDevice(fixture.Options with { Allocator = new HeapAllocator() })));

    [Fact]
    public void CreateDevice_OnAnotherLogger_Throws() => ConformanceFixture.Run(static fixture =>
    {
        using Logger other = new(new LoggerOptions { Sinks = [] });
        _ = Assert.Throws<ArgumentException>(() => fixture.CreateDevice(fixture.Options with { Logger = other }));
    });
}
