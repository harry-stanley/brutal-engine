using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

// AC1: the member checklist mirrors IBackendDevice, member by member, with the rows that exercise each on a real device.
// CreateSurface (a window surface from a WindowSurfaceSource) arrives with the backend's public device creation, and with
// it the interface declaration; until then the reflection row checks that the device has every other member, with the
// interface's signature.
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
        ["TryReadTimestamps"] = [nameof(Timestamps_RealDevice_NoFrameHasResults)],
        ["WaitIdle"] = [nameof(Frames_RealDevice_NewSlotsCompleteAndWaitIdleWaits), nameof(Swapchains_WaitIdle_WaitsPresentFences)],
        ["ValidationErrors"] = [nameof(Statistics_RealDevice_MirrorTheInstance)],
        ["ValidationWarnings"] = [nameof(Statistics_RealDevice_MirrorTheInstance)],
        ["InjectValidationError"] = [nameof(Canary_RealDevice_OneErrorAtTheNextExecute), nameof(Canary_NoValidation_Throws)],
        ["Dispose"] = [nameof(Dispose_LiveObjects_DestroysEveryObjectOnce)],
    };

    private static readonly string[] _withTheInterfaceDeclaration = ["CreateSurface"];

    [Fact]
    public void EveryMember_HasTestRow()
    {
        string[] members = [.. InterfaceMembers().Select(m => m.Name).Distinct()];
        List<string> problems = [];
        foreach (string member in members)
        {
            if (_withTheInterfaceDeclaration.Contains(member))
            {
                continue;
            }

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
        foreach (MemberInfo member in InterfaceMembers().Where(m => !_withTheInterfaceDeclaration.Contains(m.Name)))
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
    public void Timestamps_RealDevice_NoFrameHasResults()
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

    private static bool IsTestRow(string name) =>
        typeof(VulkanDeviceTests).GetMethod(name) is { } method && (method.IsDefined(typeof(FactAttribute)) || method.IsDefined(typeof(TheoryAttribute)));
}
