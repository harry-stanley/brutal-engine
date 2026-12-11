using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Brutal;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Vma;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Memory;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Memory;

/// <summary>
/// The VMA imports that allocation-free members call are bound when the allocator is created, so their first call
/// allocates nothing on the JIT.
/// </summary>
/// <remarks>
/// The two GPU rows prove the binding only in a process where nothing has called the import yet: run each alone through
/// the test apphost (<c>-method</c>). In a class or assembly run an earlier row has already bound it, and they pass
/// either way.
/// </remarks>
public sealed unsafe class VmaImportBindingTests
{
    // Every VMA function the backend reaches from a member the front end documents as allocating nothing: a buffer's or
    // texture's Destroy, directly or through the deletion queue BeginFrame drains (BufferFactory's and TextureFactory's
    // native forwarders).
    private static string[] InFrame => ["Vma.PInvoke.vmaDestroyBuffer", "Vma.PInvoke.vmaDestroyImage"];

    // Every other VMA function the backend calls, each where the work allocates anyway.
    private static string[] OutsideFrames =>
    [
        "Vma.PInvoke.vmaCreateAllocator", // device creation
        "Vma.PInvoke.vmaDestroyAllocator", // device disposal, and the factory's rollback
        "Vma.PInvoke.vmaCreateBuffer", // object creation
        "Vma.PInvoke.vmaCreateImage", // object creation
        "Vma.PInvoke.vmaSetAllocationName", // object creation
        "VmaAllocatorEx.GetMemoryProperties", // a failed creation's out-of-memory log
        "VmaAllocatorEx.GetHeapBudgets", // a failed creation's out-of-memory log
        "VmaAllocatorEx.CalculateStatistics", // the leak check at disposal
    ];

    public static TheoryData<int, Exception> BindingFailures => new()
    {
        { 1, new EntryPointNotFoundException("Unable to find an entry point named 'vmaDestroyBuffer' in shared library 'vma'.") },
        { 2, new EntryPointNotFoundException("Unable to find an entry point named 'vmaDestroyImage' in shared library 'vma'.") },
        { 1, new DllNotFoundException("Unable to load shared library 'vma'.") },
        { 2, new DllNotFoundException("Unable to load shared library 'vma' (second).") },
    };

    [Fact]
    [Trait("Category", "Gpu")]
    public void FirstImageDestroy_AfterDeviceCreation_AllocatesNothing()
    {
        long allocated = MeasureFirstDestroy(image: true);

        Assert.Equal(0, allocated);
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public void FirstBufferDestroy_AfterDeviceCreation_AllocatesNothing()
    {
        long allocated = MeasureFirstDestroy(image: false);

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Binding_CoversEveryInFrameEntryPoint()
    {
        RecordingVma native = new();
        RecordingImports imports = new();

        Result<VmaHandle> result = VmaAllocatorFactory.Create(native, imports, Request(), new VulkanCallGate());

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(RecordingVma.ScriptedHandle, result.Value.VkHandle.VkHandle);
        Assert.Equal(1, native.Calls);

        // Each import is called once, on the allocator just created, with null handles: the form VMA documents as safe.
        Assert.Equal(
            [("Vma.PInvoke.vmaDestroyBuffer", RecordingVma.ScriptedHandle, (nint)0, (nint)0), ("Vma.PInvoke.vmaDestroyImage", RecordingVma.ScriptedHandle, (nint)0, (nint)0)],
            imports.Calls);
        Assert.Subset(imports.Calls.Select(c => c.Name).ToHashSet(StringComparer.Ordinal), InFrame.ToHashSet(StringComparer.Ordinal));
        Assert.Empty(imports.DestroyedAllocators);

        // The lists above are the backend's whole use of VMA: a new call fails this row until it is listed (and, when an
        // allocation-free member reaches it, bound).
        Assert.Equal(
            InFrame.Concat(OutsideFrames).Order(StringComparer.Ordinal),
            VmaCallsIn(typeof(VmaAllocatorFactory).Assembly));
    }

    [Theory]
    [MemberData(nameof(BindingFailures))]
    public void BindingFailure_FailsDeviceCreation(int failingCall, Exception failure)
    {
        RecordingVma native = new();
        RecordingImports imports = new() { FailingCall = failingCall, Failure = failure };
        VulkanCallGate gate = new();

        Result<VmaHandle> result = VmaAllocatorFactory.Create(native, imports, Request(), gate);

        Assert.Equal(new EngineError(ErrorKind.Unavailable, "VMA library missing: " + failure.Message), result.Error);

        // The failing call was the last one, and the allocator it was binding is destroyed, once.
        Assert.Equal(failingCall, imports.Calls.Count);
        Assert.Equal([(nint)RecordingVma.ScriptedHandle], imports.DestroyedAllocators);
        Assert.Equal(1, native.Calls);
        Assert.False(gate.IsLost);
    }

    [Fact]
    public void BindingFailure_OtherException_Propagates()
    {
        RecordingImports imports = new() { FailingCall = 1, Failure = new InvalidOperationException("not a binding failure") };

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(
            () => VmaAllocatorFactory.Create(new RecordingVma(), imports, Request(), new VulkanCallGate()));

        Assert.Equal("not a binding failure", thrown.Message);
    }

    [Fact]
    public void BindingFailure_OtherException_DestroysAllocatorAndRethrowsUnchanged()
    {
        InvalidOperationException failure = new("not a binding failure");
        RecordingVma native = new();
        RecordingImports imports = new() { FailingCall = 1, Failure = failure };
        VulkanCallGate gate = new();

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(
            () => VmaAllocatorFactory.Create(native, imports, Request(), gate));

        // The caller never receives the allocator, so the factory destroys it, once, before the same exception leaves.
        Assert.Same(failure, thrown);
        Assert.Equal([(nint)RecordingVma.ScriptedHandle], imports.DestroyedAllocators);
        Assert.Single(imports.Calls);
        Assert.Equal(1, native.Calls);
        Assert.False(gate.IsLost);
    }

    [Fact]
    public void CreationFailure_BindsNothing()
    {
        RecordingVma native = new() { Result = VkResult.ErrorOutOfHostMemory };
        RecordingImports imports = new();

        Result<VmaHandle> result = VmaAllocatorFactory.Create(native, imports, Request(), new VulkanCallGate());

        Assert.Equal(new EngineError(ErrorKind.OutOfMemory, "vmaCreateAllocator failed", (int)VkResult.ErrorOutOfHostMemory), result.Error);
        Assert.Empty(imports.Calls);
        Assert.Empty(imports.DestroyedAllocators);
    }

    // Creates a device and its allocator through the factory's real path, then one image or buffer through raw VMA (its
    // creation allocates: object creation does), and measures the process's first destroy of that kind. The destroy is
    // the call the backend's forwarders make (TextureFactory's and BufferFactory's), without the factories around it.
    private static long MeasureFirstDestroy(bool image)
    {
        ValidationLog sink = new();
        (Logger logger, LogCategory category) = ValidationLog.Create(sink);
        long allocated;
        using (logger)
        {
            using VulkanInstance instance = GpuDevices.CreateInstance(category, []);
            GpuDevices.Adapter adapter = GpuDevices.Suitable(instance)[0];
            using (VulkanDeviceCore core = GpuAllocators.CreateDevice(instance, adapter, withoutBudget: false))
            {
                Result<VmaHandle> created = VmaAllocatorFactory.Create(core, new VulkanCallGate());
                Assert.True(created.IsSuccess, $"{adapter.Candidate.Name}: {created}");
                VmaAllocatorHandle vma = created.Value.VkHandle;
                try
                {
                    allocated = image ? DestroyNewImage(vma) : DestroyNewBuffer(vma);
                }
                finally
                {
                    created.Value.Destroy();
                }

                TestContext.Current.TestOutputHelper?.WriteLine($"{adapter.Candidate.Name}: first {(image ? "vmaDestroyImage" : "vmaDestroyBuffer")} allocated {allocated} bytes");
            }

            Assert.Equal((0L, 0L), (instance.ValidationErrors, instance.ValidationWarnings));
        }

        Assert.DoesNotContain(sink.Entries, e => e.Level >= LogLevel.Warning);
        return allocated;
    }

    private static long DestroyNewImage(VmaAllocatorHandle vma)
    {
        VkImageCreateInfo info = new()
        {
            ImageType = VkImageType._2D,
            Format = VkFormat.R8G8B8A8UNorm,
            Extent = new VkExtent3D { Width = 4, Height = 4, Depth = 1 },
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = VkSampleCountFlags._1Bit,
            Tiling = VkImageTiling.Optimal,
            Usage = VkImageUsageFlags.SampledBit,
            SharingMode = VkSharingMode.Exclusive,
            InitialLayout = VkImageLayout.Undefined,
        };
        VmaAllocationCreateInfo placement = new() { Usage = VmaMemoryUsage.Auto };
        VkImage image;
        VmaAllocation allocation;
        Assert.Equal(VkResult.Success, Vma.PInvoke.vmaCreateImage(vma, &info, &placement, &image, &allocation, (VmaAllocationInfo*)null));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Vma.PInvoke.vmaDestroyImage(vma, image, allocation);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static long DestroyNewBuffer(VmaAllocatorHandle vma)
    {
        VkBufferCreateInfo info = new() { Size = new ByteSize64(256), Usage = VkBufferUsageFlags.TransferSrcBit, SharingMode = VkSharingMode.Exclusive };
        VmaAllocationCreateInfo placement = new() { Usage = VmaMemoryUsage.Auto };
        VkBuffer buffer;
        VmaAllocation allocation;
        Assert.Equal(VkResult.Success, Vma.PInvoke.vmaCreateBuffer(vma, &info, &placement, &buffer, &allocation, (VmaAllocationInfo*)null));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Vma.PInvoke.vmaDestroyBuffer(vma, buffer, allocation);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    // Every method of BRUTAL's VMA bindings (Vma.PInvoke) and generated allocator calls (VmaAllocatorEx) that IL in the
    // assembly calls or takes the address of, as "<type>.<method>": the search of the backend's VMA uses, made from the
    // compiled code rather than kept by hand.
    private static string[] VmaCallsIn(Assembly assembly)
    {
        Dictionary<short, OpCode> opcodes = [];
        foreach (FieldInfo field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var opcode = (OpCode)field.GetValue(null)!;
            opcodes[opcode.Value] = opcode;
        }

        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        SortedSet<string> found = new(StringComparer.Ordinal);
        foreach (Type type in assembly.GetTypes())
        {
            foreach (MethodBase method in type.GetMethods(Declared).Concat<MethodBase>(type.GetConstructors(Declared)))
            {
                byte[] il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
                for (int at = 0; at < il.Length;)
                {
                    OpCode opcode = opcodes[il[at] == 0xFE ? unchecked((short)(0xFE00 | il[at + 1])) : il[at]];
                    at += opcode.Size;
                    if (opcode.OperandType == OperandType.InlineMethod)
                    {
                        MethodBase? callee = method.Module.ResolveMethod(
                            BitConverter.ToInt32(il, at),
                            type.IsGenericType ? type.GetGenericArguments() : null,
                            method.IsGenericMethod ? method.GetGenericArguments() : null);
                        if (callee?.DeclaringType == typeof(Vma.PInvoke) || callee?.DeclaringType == typeof(VmaAllocatorEx))
                        {
                            found.Add((callee.DeclaringType == typeof(Vma.PInvoke) ? "Vma.PInvoke." : "VmaAllocatorEx.") + callee.Name);
                        }
                    }

                    at += opcode.OperandType switch
                    {
                        OperandType.InlineNone => 0,
                        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                        OperandType.InlineVar => 2,
                        OperandType.InlineI8 or OperandType.InlineR => 8,
                        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, at)),
                        _ => 4,
                    };
                }
            }
        }

        return [.. found];
    }

    private static VmaAllocatorFactory.Request Request() => new(
        new VkInstance(0x1100),
        new VkPhysicalDevice(0x2200),
        new VkDevice(0x3300),
        new VkGetInstanceProcAddr((delegate* unmanaged[Cdecl]<VkInstance, byte*, PfnVkVoidFunction>)0x4400),
        new VkGetDeviceProcAddr((delegate* unmanaged[Cdecl]<VkDevice, byte*, PfnVkVoidFunction>)0x5500),
        MemoryBudget: true);

    /// <summary>
    /// Records the binding's calls (the entry point, the allocator and the two handles) and the rollback's destroys,
    /// and throws a scripted exception from the Nth binding call. Never reaches VMA, so a scripted allocator handle is safe.
    /// </summary>
    private sealed class RecordingImports : VmaImports.INative
    {
        public int FailingCall { get; init; }

        public Exception? Failure { get; init; }

        public List<(string Name, nint Allocator, nint Handle, nint Allocation)> Calls { get; } = [];

        public List<nint> DestroyedAllocators { get; } = [];

        public void DestroyBuffer(VmaAllocatorHandle allocator, VkBuffer buffer, VmaAllocation allocation) =>
            Record("Vma.PInvoke.vmaDestroyBuffer", allocator, buffer.VkHandle, allocation.VkHandle);

        public void DestroyImage(VmaAllocatorHandle allocator, VkImage image, VmaAllocation allocation) =>
            Record("Vma.PInvoke.vmaDestroyImage", allocator, image.VkHandle, allocation.VkHandle);

        public void DestroyAllocator(VmaAllocatorHandle allocator) => DestroyedAllocators.Add(allocator.VkHandle);

        private void Record(string name, VmaAllocatorHandle allocator, nint handle, nint allocation)
        {
            Calls.Add((name, allocator.VkHandle, handle, allocation));
            if (Calls.Count == FailingCall && Failure is not null)
            {
                throw Failure;
            }
        }
    }
}
