using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Tests.DeviceCreation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

// The member checklist mirrors IBackendDevice, member by member, with the rows that exercise each on a real device: a
// row of this class by its name, a row of another class by its namespace-qualified class name and the method.
public sealed partial class VulkanDeviceTests
{
    private static readonly Dictionary<string, string[]> _memberRows = new()
    {
        ["Adapter"] = [nameof(Properties_RealDevice_ReportTheCoreAndAdapter)],
        ["Capabilities"] = [nameof(Properties_RealDevice_ReportTheCoreAndAdapter)],
        ["GetFormatSupport"] = [nameof(Properties_RealDevice_ReportTheCoreAndAdapter)],
        ["CreateBuffer"] = [nameof(Buffers_RealDevice_CreateMappedWhereHostAndDestroy)],
        ["CreateTexture"] = [nameof(Textures_RealDevice_CreateAndDestroy)],
        ["CreateTextureView"] = [nameof(Views_RealDevice_ViewTheTextureTheHandleNames), nameof(Views_DestroyedTexture_ReturnsStaleTextureWithoutView)],
        ["CreateSampler"] = [nameof(Samplers_RealDevice_CreateAndDestroy)],
        ["CreateShaderModule"] = [nameof(Shaders_RealDevice_CreateFromSpirVOnly)],
        ["CreateBindGroupLayout"] = [nameof(Layouts_RealDevice_GroupsResolveInOrder)],
        ["CreatePipelineLayout"] = [nameof(Layouts_RealDevice_GroupsResolveInOrder), nameof(Layouts_RealDevice_NoGroups)],
        ["CreateBindGroup"] = [nameof(Frames_RealDevice_ComputeFrameWithBothGroupLifetimes), nameof(BindGroups_FrameGroup_ForgottenAtItsSlotsNextBeginFrame), nameof(BindGroups_FortyEntries_SlicedAndFrameGroupsAllocateNothing)],
        ["CreateGraphicsPipeline"] = [nameof(Pipelines_RealDevice_GraphicsWithAndWithoutFragment)],
        ["CreateComputePipeline"] = [nameof(Pipelines_RealDevice_ComputeInItsOwnTable)],
        ["SetDebugName"] = [nameof(Names_RealDevice_EveryKindNamesItsObject)],
        ["Destroy"] = [nameof(Dispose_LiveObjects_DestroysEveryObjectOnce), nameof(Destroy_StaleOrUndefined_DestroysNothing), nameof(BindGroups_DestroyPersistent_FreesItsSet)],
        ["CreateSurface"] = [$"{typeof(VulkanDeviceSurfaceTests).FullName}.{nameof(VulkanDeviceSurfaceTests.CreateSurface_FromSource_Succeeds)}", $"{typeof(VulkanDeviceSurfaceTests).FullName}.{nameof(VulkanDeviceSurfaceTests.CreateSurface_SelectionSurface_IsReused)}"],
        ["DestroySurface"] = [nameof(Swapchains_DestroySurface_DestroysOwnedSurface)],
        ["CreateSwapchain"] = [nameof(Swapchains_RealDevice_RegisterImagesAndRecreate), nameof(Swapchains_PresentModeNotOffered_FallsBackAndWarns)],
        ["DestroySwapchain"] = [nameof(Swapchains_RealDevice_RegisterImagesAndRecreate)],
        ["GetSwapchainImage"] = [nameof(Swapchains_RealDevice_RegisterImagesAndRecreate)],
        ["AcquireImage"] = [nameof(SteadyFrames_DoNotAllocate)],
        ["Present"] = [nameof(SteadyFrames_DoNotAllocate)],
        ["WaitForFrame"] = [nameof(Frames_RealDevice_NewSlotsCompleteAndWaitIdleWaits), nameof(Frames_RealDevice_ComputeFrameWithBothGroupLifetimes)],
        ["IsFrameComplete"] = [nameof(Frames_RealDevice_NewSlotsCompleteAndWaitIdleWaits)],
        ["BeginFrame"] = [nameof(Frames_RealDevice_ComputeFrameWithBothGroupLifetimes), nameof(BindGroups_FrameGroup_ForgottenAtItsSlotsNextBeginFrame)],
        ["Execute"] = [nameof(Execute_PrologueOrder), nameof(Frames_RealDevice_ComputeFrameWithBothGroupLifetimes), nameof(SteadyFrames_DoNotAllocate)],
        ["TryReadTimestamps"] =
        [
            nameof(Timestamps_NoQueriesWritten_ReturnsFalse),
            $"{typeof(Timing.TimestampTests).FullName}.{nameof(Timing.TimestampTests.LabelledPasses_TicksDoNotDecrease)}",
            $"{typeof(Timing.TimestampTests).FullName}.{nameof(Timing.TimestampTests.Read_BeforeComplete_False)}",
            $"{typeof(Timing.TimestampTests).FullName}.{nameof(Timing.TimestampTests.Read_AfterLoss_False)}",
            $"{typeof(Timing.TimestampTests).FullName}.{nameof(Timing.TimestampTests.Read_AfterFailedExecute_False)}",
            $"{typeof(Timing.TimestampTests).FullName}.{nameof(Timing.TimestampTests.Read_AfterBeginFrame_StillTheLastFrame)}",
            $"{typeof(Timing.TimestampTests).FullName}.{nameof(Timing.TimestampTests.WithoutTimestampQueries_NoPoolsAndReadsAreFalse)}",
            $"{typeof(Timing.QueryPoolsTests).FullName}.{nameof(Timing.QueryPoolsTests.Grow_Once_ThenNoAllocation)}",
        ],
        ["WaitIdle"] = [nameof(Frames_RealDevice_NewSlotsCompleteAndWaitIdleWaits), nameof(Swapchains_WaitIdle_WaitsPresentFences)],
        ["ValidationErrors"] = [nameof(Statistics_RealDevice_MirrorTheInstance)],
        ["ValidationWarnings"] = [nameof(Statistics_RealDevice_MirrorTheInstance)],
        ["InjectValidationError"] = [nameof(Canary_RealDevice_OneErrorAtTheNextExecute), nameof(Canary_NoValidation_Throws)],
        ["Dispose"] = [nameof(Dispose_LiveObjects_DestroysEveryObjectOnce), $"{typeof(VulkanDeviceDisposeTests).FullName}.{nameof(VulkanDeviceDisposeTests.Dispose_LeakedObjects_DestroysInOrder)}"],
        ["DisposeForRecovery"] = [$"{typeof(VulkanDeviceDisposeTests).FullName}.{nameof(VulkanDeviceDisposeTests.DisposeForRecovery_LeakedObjects_DestroysInOrderWithoutReporting)}"],
    };

    [Fact]
    public void EveryMember_HasTestRow()
    {
        string[] members = [.. InterfaceMembers().Select(m => m.Name).Distinct()];
        List<string> problems = [];
        foreach (string member in members)
        {
            if (!_memberRows.TryGetValue(member, out string[]? rows))
            {
                problems.Add($"{member}: no row in the checklist");
                continue;
            }

            problems.AddRange(rows.Where(row => !IsTestRow(row)).Select(row => $"{member}: {row} isn't a test of this class"));
        }

        problems.AddRange(_memberRows.Keys.Except(members).Select(key => $"{key}: in the checklist but not a member of IBackendDevice"));
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public void EveryMember_HasTheInterfaceSignature()
    {
        List<string> missing = [];
        foreach (MemberInfo member in InterfaceMembers())
        {
            bool found = member switch
            {
                PropertyInfo property => typeof(VulkanDevice).GetProperty(property.Name, BindingFlags.Public | BindingFlags.Instance)?.PropertyType == property.PropertyType,
                MethodInfo method => typeof(VulkanDevice).GetMethod(method.Name, BindingFlags.Public | BindingFlags.Instance, [.. method.GetParameters().Select(p => p.ParameterType)]) is { } own
                    && own.ReturnType == method.ReturnType,
                _ => false,
            };
            if (!found)
            {
                missing.Add(member.ToString()!);
            }
        }

        Assert.True(missing.Count == 0, "VulkanDevice lacks: " + string.Join("; ", missing));
    }

    [Fact]
    public void VulkanDevice_DeclaresTheInterface() => Assert.True(typeof(IBackendDevice).IsAssignableFrom(typeof(VulkanDevice)));

    // A frame that wrote no timestamps has none to read, on a device with timestamp queries or without: asking for two
    // ticks from it, or from a slot never submitted, is false and leaves them alone.
    [Fact]
    public void Timestamps_NoQueriesWritten_ReturnsFalse()
    {
        OnEveryAdapter(d =>
        {
            Span<ulong> ticks = [7, 7];

            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(Empty(0)).IsSuccess && d.Device.WaitForFrame(0).IsSuccess, d.Name);

            Assert.False(d.Device.TryReadTimestamps(0, ticks));
            Assert.False(d.Device.TryReadTimestamps(1, ticks));
            Assert.Equal([7ul, 7], ticks.ToArray());
        });
    }

    // IDisposable's Dispose is IBackendDevice's too.
    private static IEnumerable<MemberInfo> InterfaceMembers() =>
        typeof(IBackendDevice).GetMembers().Concat(typeof(IDisposable).GetMembers()).Where(m => m is PropertyInfo || (m is MethodInfo method && !method.IsSpecialName));

    // A row of another class names it namespace-qualified ("Namespace.Class.Method"), so classes that share a simple
    // name (the two VulkanBackendTests) never make the lookup ambiguous.
    private static bool IsTestRow(string row)
    {
        int dot = row.LastIndexOf('.');
        Type? type = dot < 0 ? typeof(VulkanDeviceTests) : typeof(VulkanDeviceTests).Assembly.GetType(row[..dot]);
        return type?.GetMethod(row[(dot + 1)..]) is { } method && (method.IsDefined(typeof(FactAttribute)) || method.IsDefined(typeof(TheoryAttribute)));
    }
}
