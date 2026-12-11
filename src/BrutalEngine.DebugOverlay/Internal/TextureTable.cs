using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// The overlay's textures: honours ImGui's texture requests and maps the texture ids ImGui draws with to bind groups
/// (docs/design/debug-overlay.md section 4, "Textures (<c>RendererHasTextures</c>)").
/// </summary>
/// <remarks>
/// <para>
/// <b>Ids.</b> A texture id is the index of the texture's entry in the table plus one, never a GPU handle, so 0 stays
/// ImGui's invalid id. Each entry holds the texture and its persistent bind group.
/// </para>
/// <para>
/// <b>Threading.</b> The device's owner thread only. <see cref="Update"/> runs inside the overlay's ImGui scope;
/// <see cref="Lookup"/> and <see cref="DestroyAll"/> make no ImGui call.
/// </para>
/// </remarks>
/// <param name="device">The overlay's device; not owned.</param>
/// <param name="objects">The bind group layout and sampler of every texture's bind group.</param>
/// <param name="log">The overlay's log category.</param>
internal sealed unsafe class TextureTable(GraphicsDevice device, OverlayGpuObjects objects, LogCategory log)
{
    // Indexed by texture id minus one.
    private readonly List<Entry> _entries = [];

    // One bit per ErrorKind already logged.
    private uint _loggedKinds;

    /// <summary>Honours the texture requests in <paramref name="drawData"/>, in list order.</summary>
    /// <param name="drawData">The draw data ImGui last rendered; null or without a texture list: nothing to do.</param>
    /// <returns>
    /// Success; or the first failure, after every other texture has been handled: <see cref="ErrorKind.Unsupported"/>
    /// for a format other than <c>RGBA32</c>, or the device's error, unchanged (<see cref="ErrorKind.Unavailable"/> on a
    /// lost device). A failed texture keeps its <c>Status</c>, so ImGui asks again next frame, and the first failure
    /// of each <see cref="ErrorKind"/> logs one <see cref="LogLevel.Warning"/>.
    /// </returns>
    /// <remarks>
    /// Call inside the overlay's ImGui scope. By <c>Status</c>: <c>WantCreate</c> creates an
    /// <see cref="TextureFormat.Rgba8Unorm"/> texture of the request's size with <see cref="TextureUsage.Sampled"/> and
    /// <see cref="TextureUsage.CopyDestination"/>, writes every texel, creates a persistent bind group of its default view
    /// and the overlay's sampler, then sets the id and <c>OK</c>; a failed write or bind group destroys the new texture
    /// again. The write reads ImGui's pixels at their pitch (<c>GetPitch</c>) from <c>GetPixelsAt(0, 0)</c>. Any other
    /// status: nothing, and no device call.
    /// </remarks>
    public Result Update(ImDrawDataPtr drawData)
    {
        if (drawData.IsNull() || drawData.Textures.IsNull())
        {
            return Result.Success;
        }

        Result first = Result.Success;
        foreach (ImTextureDataPtr texture in drawData.Textures.Value)
        {
            Result handled = texture.Status switch
            {
                ImTextureStatus.WantCreate => Create(texture),
                _ => Result.Success,
            };
            if (first.IsSuccess && handled.IsFailure)
            {
                first = handled;
            }
        }

        return first;
    }

    /// <summary>Returns the bind group of the texture a draw command names.</summary>
    /// <param name="id">The command's texture id (<c>ImTextureID</c>'s value).</param>
    /// <returns>The texture's persistent bind group: the texture at binding 0, the sampler at 1.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="id"/> isn't a live entry of the table: an overlay bug.</exception>
    public BindGroupHandle Lookup(nint id) => _entries[IndexOf(id)].BindGroup;

    /// <summary>Destroys every texture and bind group the table holds; a second call does nothing.</summary>
    /// <remarks>Makes no ImGui call, so it runs after the context is gone. The device's exceptions propagate.</remarks>
    public void DestroyAll()
    {
        for (int i = 0; i < _entries.Count; i++)
        {
            Entry entry = _entries[i];
            if (!entry.Texture.IsNull)
            {
                _entries[i] = default;
                device.Destroy(entry.BindGroup);
                device.Destroy(entry.Texture);
            }
        }

        _entries.Clear();
    }

    private Result Create(ImTextureDataPtr texture)
    {
        if (texture.Format != ImTextureFormat.RGBA32)
        {
            return Fail(new EngineError(ErrorKind.Unsupported, $"Overlay: ImGui asked for a {texture.Format} texture; the overlay creates RGBA32 textures only."));
        }

        // Room for the entry first, so nothing can fail once the GPU objects exist.
        _entries.EnsureCapacity(_entries.Count + 1);

        Result<TextureHandle> created = device.CreateTexture(new TextureDescription
        {
            Format = TextureFormat.Rgba8Unorm,
            Width = texture.Width,
            Height = texture.Height,
            Usage = TextureUsage.Sampled | TextureUsage.CopyDestination,
            DebugName = "DebugOverlay texture",
        });
        if (!created.TryGetValue(out TextureHandle handle))
        {
            return Fail(created.Error);
        }

        Result written = Write(texture, handle, 0, 0, texture.Width, texture.Height);
        if (written.TryGetError(out EngineError error))
        {
            device.Destroy(handle);
            return Fail(error);
        }

        Result<BindGroupHandle> group = device.CreateBindGroup(new BindGroupDescription
        {
            Layout = objects.BindGroupLayout,
            Entries = new[] { BindGroupEntry.FromTexture(0, device.GetDefaultView(handle)), BindGroupEntry.FromSampler(1, objects.Sampler) },
            DebugName = "DebugOverlay texture bind group",
        });
        if (!group.TryGetValue(out BindGroupHandle bindGroup))
        {
            device.Destroy(handle);
            return Fail(group.Error);
        }

        int index = _entries.Count;
        _entries.Add(new Entry(handle, bindGroup));

        texture.SetTexID(new ImTextureID(index + 1));
        texture.SetStatus(ImTextureStatus.OK);
        return Result.Success;
    }

    // One write of the rectangle, from ImGui's pixels at their own pitch.
    private Result Write(ImTextureDataPtr texture, TextureHandle target, int x, int y, int width, int height)
    {
        byte* start = (byte*)texture.GetPixelsAt(x, y);
        byte* end = (byte*)texture.GetPixels() + texture.GetSizeInBytes();

        // Sound: the span runs from the rectangle's first texel to the end of the pixel buffer ImGui owns (GetSizeInBytes
        // bytes from GetPixels), and the device reads only the rectangle's rows of it, after checking the region against
        // the texture and the span's length.
        var data = new ReadOnlySpan<byte>(start, (int)Math.Max(0, end - start));
        return device.WriteTexture(
            new TextureWrite { Target = new TextureLocation(target), Region = new TextureRegion(x, y, width, height), BytesPerRow = texture.GetPitch() },
            data);
    }

    private int IndexOf(nint id)
    {
        nint index = id - 1;
        if (index < 0 || index >= _entries.Count || _entries[(int)index].Texture.IsNull)
        {
            throw new InvalidOperationException($"Overlay: texture id {id} isn't a live texture of the overlay; ImGui was given an id the overlay didn't issue or already destroyed.");
        }

        return (int)index;
    }

    // The first failure of each kind logs a warning; the texture keeps its status, so ImGui asks again next frame.
    private Result Fail(EngineError error)
    {
        uint kind = 1u << ((int)error.Kind & 31);
        if ((_loggedKinds & kind) == 0)
        {
            _loggedKinds |= kind;
            log.Warning($"Overlay: a texture request failed with {error.Kind} and is retried each frame; later {error.Kind} failures aren't logged: {error.Message}");
        }

        return error;
    }

    private readonly record struct Entry(TextureHandle Texture, BindGroupHandle BindGroup);
}
