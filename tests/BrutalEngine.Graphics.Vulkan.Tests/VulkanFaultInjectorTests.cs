using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.VulkanApi;
using CsCheck;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

public sealed class VulkanFaultInjectorTests
{
    private static readonly VulkanCall[] _calls = Enum.GetValues<VulkanCall>();

    [Fact]
    public void FailNth_FiresOnceAtN() => AssertFiresOnceAtN(throws: false);

    [Fact]
    public void ThrowNth_FiresOnceAtN() => AssertFiresOnceAtN(throws: true);

    [Fact]
    public void ThrowNth_FiresAtTheArmedCallOnly()
    {
        VulkanFaultInjector faults = new();
        InvalidOperationException armed = new("injected");
        faults.ThrowNth(VulkanCall.CreateImageView, 2, armed);

        Assert.False(faults.TryTake(VulkanCall.CreateImageView, out VkResult first));
        Assert.False(faults.TryTake(VulkanCall.CreateSemaphore, out _));
        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(() => faults.TryTake(VulkanCall.CreateImageView, out _));
        Assert.False(faults.TryTake(VulkanCall.CreateImageView, out VkResult after));

        Assert.Same(armed, thrown);
        Assert.Equal((VkResult.Success, VkResult.Success), (first, after));
    }

    [Fact]
    public void CallCount_MatchesTheEnum()
    {
        // The injector sizes its arrays from a constant (the backend uses no reflection); this keeps it in step.
        Assert.Equal(VulkanFaultInjector.CallCount, _calls.Length);
    }

    [Fact]
    public void TryTake_NothingArmed_ReturnsFalseForEveryCall()
    {
        VulkanFaultInjector faults = new();

        Assert.All(_calls, call => Assert.False(faults.TryTake(call, out _)));
    }

    [Fact]
    public void FailNth_AfterTheFaultFired_CanArmAgain()
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
        Assert.True(faults.TryTake(VulkanCall.WaitForFences, out _));

        faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.ErrorDeviceLost);

        Assert.True(faults.TryTake(VulkanCall.WaitForFences, out VkResult result));
        Assert.Equal(VkResult.ErrorDeviceLost, result);
    }

    [Fact]
    public void FailNth_AlreadyArmed_Throws()
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateBuffer, 3, VkResult.ErrorOutOfDeviceMemory);

        Assert.Throws<InvalidOperationException>(() => faults.FailNth(VulkanCall.CreateBuffer, 1, VkResult.ErrorDeviceLost));
    }

    [Fact]
    public void FailNth_InvalidArguments_Throw()
    {
        VulkanFaultInjector faults = new();

        Assert.Throws<ArgumentOutOfRangeException>(() => faults.FailNth(VulkanCall.CreateBuffer, 0, VkResult.ErrorDeviceLost));
        Assert.Throws<ArgumentOutOfRangeException>(() => faults.FailNth(VulkanCall.CreateBuffer, -1, VkResult.ErrorDeviceLost));
        Assert.Throws<ArgumentOutOfRangeException>(() => faults.FailNth((VulkanCall)_calls.Length, 1, VkResult.ErrorDeviceLost));
        Assert.Throws<ArgumentException>(() => faults.FailNth(VulkanCall.CreateBuffer, 1, VkResult.Success));
    }

    [Fact]
    public void TryTake_UndefinedCall_Throws()
    {
        VulkanFaultInjector faults = new();

        Assert.Throws<ArgumentOutOfRangeException>(() => faults.TryTake((VulkanCall)(-1), out _));
    }

    [Fact]
    public void ThrowNth_AfterTheFaultFired_CanArmEitherKindAgain()
    {
        VulkanFaultInjector faults = new();
        faults.ThrowNth(VulkanCall.CreateFence, 1, new InvalidOperationException("first"));
        _ = Assert.Throws<InvalidOperationException>(() => faults.TryTake(VulkanCall.CreateFence, out _));

        // A result armed after a fired throw returns it: the fired exception is gone.
        faults.FailNth(VulkanCall.CreateFence, 1, VkResult.ErrorOutOfHostMemory);
        Assert.True(faults.TryTake(VulkanCall.CreateFence, out VkResult result));
        Assert.Equal(VkResult.ErrorOutOfHostMemory, result);

        // And a throw armed after a fired result throws.
        InsufficientMemoryException second = new("second");
        faults.ThrowNth(VulkanCall.CreateFence, 1, second);
        Assert.Same(second, Assert.Throws<InsufficientMemoryException>(() => faults.TryTake(VulkanCall.CreateFence, out _)));
    }

    [Fact]
    public void ThrowNth_AlreadyArmed_ThrowsAndKeepsTheArmedFault()
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateBuffer, 2, VkResult.ErrorOutOfDeviceMemory);
        InvalidOperationException armed = new("armed");
        faults.ThrowNth(VulkanCall.CreateImage, 1, armed);

        Assert.Throws<InvalidOperationException>(() => faults.ThrowNth(VulkanCall.CreateBuffer, 1, new InvalidOperationException("refused")));
        Assert.Throws<InvalidOperationException>(() => faults.ThrowNth(VulkanCall.CreateImage, 1, new InvalidOperationException("refused")));
        Assert.Throws<InvalidOperationException>(() => faults.FailNth(VulkanCall.CreateImage, 1, VkResult.ErrorDeviceLost));

        // The faults armed first still fire, each at its own occurrence and of its own kind.
        Assert.False(faults.TryTake(VulkanCall.CreateBuffer, out _));
        Assert.True(faults.TryTake(VulkanCall.CreateBuffer, out VkResult result));
        Assert.Equal(VkResult.ErrorOutOfDeviceMemory, result);
        Assert.Same(armed, Assert.Throws<InvalidOperationException>(() => faults.TryTake(VulkanCall.CreateImage, out _)));
    }

    [Fact]
    public void ThrowNth_InvalidArguments_ThrowAndArmNothing()
    {
        VulkanFaultInjector faults = new();
        InvalidOperationException exception = new("injected");

        Assert.Throws<ArgumentOutOfRangeException>("occurrence", () => faults.ThrowNth(VulkanCall.CreateBuffer, 0, exception));
        Assert.Throws<ArgumentOutOfRangeException>("occurrence", () => faults.ThrowNth(VulkanCall.CreateBuffer, -1, exception));
        Assert.Throws<ArgumentOutOfRangeException>("call", () => faults.ThrowNth((VulkanCall)(-1), 1, exception));
        Assert.Throws<ArgumentOutOfRangeException>("call", () => faults.ThrowNth((VulkanCall)_calls.Length, 1, exception));
        Assert.Throws<ArgumentNullException>("exception", () => faults.ThrowNth(VulkanCall.CreateBuffer, 1, null!));

        // The call is checked before the occurrence and the exception, and the occurrence before the exception.
        Assert.Throws<ArgumentOutOfRangeException>("call", () => faults.ThrowNth((VulkanCall)_calls.Length, 0, null!));
        Assert.Throws<ArgumentOutOfRangeException>("occurrence", () => faults.ThrowNth(VulkanCall.CreateBuffer, 0, null!));

        // Arguments are checked before the armed check, and no refused call armed anything.
        faults.FailNth(VulkanCall.CreateImage, 1, VkResult.ErrorDeviceLost);
        Assert.Throws<ArgumentNullException>("exception", () => faults.ThrowNth(VulkanCall.CreateImage, 1, null!));
        Assert.True(faults.TryTake(VulkanCall.CreateImage, out _));
        Assert.All(_calls, call => Assert.False(faults.TryTake(call, out _)));
    }

    // A target call, an occurrence, an injected result or exception, and a run of calls where the target is common, so
    // the run often reaches the occurrence and often passes it. Both kinds of fault fire at the same call.
    private static void AssertFiresOnceAtN(bool throws)
    {
        Gen<(VulkanCall Target, int Occurrence, VkResult Result, VulkanCall[] Run)> cases =
            from target in Gen.Int[0, _calls.Length - 1]
            from occurrence in Gen.Int[1, 12]
            from result in Gen.Int[0, VkResultCases.Failures.Count - 1]
            from run in Gen.Frequency((3, Gen.Const(target)), (2, Gen.Int[0, _calls.Length - 1])).Array[0, 60]
            select ((VulkanCall)target, occurrence, VkResultCases.Failures[result], run.Select(c => (VulkanCall)c).ToArray());

        cases.Sample(c =>
        {
            VulkanFaultInjector faults = new();
            InvalidOperationException armed = new("injected");
            if (throws)
            {
                faults.ThrowNth(c.Target, c.Occurrence, armed);
            }
            else
            {
                faults.FailNth(c.Target, c.Occurrence, c.Result);
            }

            List<int> fired = [];
            int targetCalls = 0;
            int expectedIndex = -1;
            for (int i = 0; i < c.Run.Length; i++)
            {
                if (c.Run[i] == c.Target && ++targetCalls == c.Occurrence)
                {
                    expectedIndex = i;
                }

                VkResult injected;
                bool taken;
                try
                {
                    taken = faults.TryTake(c.Run[i], out injected);
                }
                catch (InvalidOperationException thrown) when (throws)
                {
                    Assert.Same(armed, thrown);
                    fired.Add(i);
                    continue;
                }

                if (taken)
                {
                    Assert.False(throws, "a throwing fault returned a result");
                    fired.Add(i);
                    Assert.Equal(c.Result, injected);
                }
                else
                {
                    Assert.Equal(VkResult.Success, injected);
                }
            }

            Assert.Equal(expectedIndex < 0 ? [] : [expectedIndex], fired);
        });
    }
}
