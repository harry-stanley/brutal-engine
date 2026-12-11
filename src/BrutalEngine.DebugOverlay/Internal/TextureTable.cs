using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// The overlay's textures: honours ImGui's texture requests and maps the texture ids ImGui draws with to bind groups
/// (docs/design/debug-overlay.md section 4, "Textures (<c>RendererHasTextures</c>)" and "Device loss").
/// </summary>
/// <remarks>
/// <para>
/// <b>Ids.</b> A texture id is the index of the texture's entry in the table plus one, never a GPU handle, so 0 stays
/// ImGui's invalid id. Each entry holds the texture, its persistent bind group and the <c>ImTextureData</c> it was made
/// for. A destroyed texture's index goes onto a free list, and an index is issued again only from that list, so never
/// while its texture lives.
/// </para>
/// <para>
/// <b>Threading.</b> The device's owner thread only. <see cref="Update"/> runs inside the overlay's ImGui scope;
/// <see cref="Drop"/> enters the scope itself; <see cref="Lookup"/> and <see cref="DestroyAll"/> make no ImGui call.
/// </para>
/// </remarks>
/// <param name="device">The overlay's device; not owned.</param>
/// <param name="objects">The bind group layout and sampler of every texture's bind group.</param>
/// <param name="native">The overlay's native calls, for the scope <see cref="Drop"/> enters.</param>
/// <param name="context">The overlay's ImGui context, live as long as the table.</param>
/// <param name="log">The overlay's log category.</param>
internal sealed unsafe class TextureTable(GraphicsDevice device, OverlayGpuObjects objects, IImGuiNative native, nint context, LogCategory log)
{
    // Indexed by texture id minus one; a free entry has no texture and links to the next free index.
    private readonly List<Entry> _entries = [];
    private int _freeHead = -1;

    // A constant, so a request retried each frame builds no message; the one-time warning names the format.
    private const string NotRgba32 = "Overlay: ImGui asked for a texture in a format other than RGBA32; the overlay creates RGBA32 textures only.";

    // One bit per ErrorKind already logged.
    private uint _loggedKinds;

    /// <summary>The textures the last <see cref="Update"/> created.</summary>
    public int Created { get; private set; }

    /// <summary>The textures the last <see cref="Update"/> wrote again (<c>WantUpdates</c>).</summary>
    public int Updated { get; private set; }

    /// <summary>The textures the last <see cref="Update"/> destroyed; a texture that never got an id isn't counted.</summary>
    public int Destroyed { get; private set; }

    /// <summary>Honours the texture requests in <paramref name="drawData"/>, in list order.</summary>
    /// <param name="drawData">The draw data ImGui last rendered; null or without a texture list: nothing to do.</param>
    /// <returns>
    /// Success; or the first failure, after every other texture has been handled: <see cref="ErrorKind.Unsupported"/>
    /// for a format other than <c>RGBA32</c>, <see cref="ErrorKind.Unavailable"/> while the overlay's GPU objects are
    /// missing (lost with the device and not recreated), or the device's error, unchanged (<see cref="ErrorKind.Unavailable"/>
    /// on a lost device). A failed texture keeps its <c>Status</c>, so ImGui asks again next frame, and the first failure
    /// of each <see cref="ErrorKind"/> logs one <see cref="LogLevel.Warning"/>, once for the overlay's lifetime: a kind
    /// logged before a device loss isn't logged again after it.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// A <c>WantUpdates</c> or <c>WantDestroy</c> request names a texture id that isn't a live entry: an overlay bug.
    /// </exception>
    /// <remarks>
    /// Call inside the overlay's ImGui scope. By <c>Status</c>: <c>WantCreate</c> creates an
    /// <see cref="TextureFormat.Rgba8Unorm"/> texture of the request's size with <see cref="TextureUsage.Sampled"/> and
    /// <see cref="TextureUsage.CopyDestination"/>, writes every texel, creates a persistent bind group of its default view
    /// and the overlay's sampler, then sets the id and <c>OK</c>; a failed write or bind group destroys the new texture
    /// again. <c>WantUpdates</c> writes the one rectangle <c>UpdateRect</c>, then sets <c>OK</c>. <c>WantDestroy</c>
    /// destroys the texture and its bind group at once (the device defers the native destruction until the GPU is done
    /// with them), frees the index and sets the invalid id and <c>Destroyed</c>; a texture that never got an id is left
    /// as it is. Every write reads ImGui's pixels at their pitch (<c>GetPitch</c>) from <c>GetPixelsAt</c> of the
    /// rectangle's corner. <c>OK</c> and <c>Destroyed</c>: nothing, and no device call. Resets <see cref="Created"/>,
    /// <see cref="Updated"/> and <see cref="Destroyed"/> first, then counts each request it honours.
    /// </remarks>
    public Result Update(ImDrawDataPtr drawData)
    {
        (Created, Updated, Destroyed) = (0, 0, 0);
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
                ImTextureStatus.WantUpdates => ApplyUpdates(texture),
                ImTextureStatus.WantDestroy => Destroy(texture),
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

    /// <summary>
    /// On device loss: inside the overlay's scope, sets every texture this table issued an id to the invalid id and
    /// <c>Destroyed</c>, then forgets every entry, with no device call. ImGui then asks again for the textures still in use.
    /// </summary>
    public void Drop()
    {
        using (ImGuiScope scope = new(native, context))
        {
            foreach (Entry entry in _entries)
            {
                if (!entry.Texture.IsNull)
                {
                    // Sound: the overlay never registers user textures, so every entry's texture data is ImGui's own (the
                    // atlas) and stays in ImGui's list, which frees it only once Destroyed.
                    var texture = new ImTextureDataPtr((ImTextureData*)entry.Data);
                    texture.SetTexID(ImTextureID.Invalid);
                    texture.SetStatus(ImTextureStatus.Destroyed);
                }
            }
        }

        _entries.Clear();
        _freeHead = -1;
    }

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
        _freeHead = -1;
    }

    private Result Create(ImTextureDataPtr texture)
    {
        if (texture.Format != ImTextureFormat.RGBA32)
        {
            return Fail(new EngineError(ErrorKind.Unsupported, NotRgba32), texture.Format);
        }

        if (objects.BindGroupLayout.IsNull)
        {
            return Fail(new EngineError(ErrorKind.Unavailable, "Overlay: its GPU objects were lost with the device and aren't recreated yet."));
        }

        // Room for the entry first, so nothing can fail once the GPU objects exist.
        if (_freeHead < 0)
        {
            _entries.EnsureCapacity(_entries.Count + 1);
        }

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

        int index = _freeHead;
        if (index >= 0)
        {
            _freeHead = _entries[index].NextFree;
            _entries[index] = new Entry(handle, bindGroup, (nint)texture.Ptr, -1);
        }
        else
        {
            index = _entries.Count;
            _entries.Add(new Entry(handle, bindGroup, (nint)texture.Ptr, -1));
        }

        texture.SetTexID(new ImTextureID(index + 1));
        texture.SetStatus(ImTextureStatus.OK);
        Created++;
        return Result.Success;
    }

    private Result ApplyUpdates(ImTextureDataPtr texture)
    {
        TextureHandle target = _entries[IndexOf(texture.TexID.Value)].Texture;
        ImTextureRect rect = texture.UpdateRect;
        Result written = Write(texture, target, rect.x, rect.y, rect.w, rect.h);
        if (written.TryGetError(out EngineError error))
        {
            return Fail(error);
        }

        texture.SetStatus(ImTextureStatus.OK);
        Updated++;
        return Result.Success;
    }

    private Result Destroy(ImTextureDataPtr texture)
    {
        if (texture.TexID == ImTextureID.Invalid)
        {
            return Result.Success;
        }

        int index = IndexOf(texture.TexID.Value);
        Entry entry = _entries[index];
        device.Destroy(entry.BindGroup);
        device.Destroy(entry.Texture);
        _entries[index] = new Entry(default, default, 0, _freeHead);
        _freeHead = index;
        texture.SetTexID(ImTextureID.Invalid);
        texture.SetStatus(ImTextureStatus.Destroyed);
        Destroyed++;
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

    // The first failure of each kind logs a warning, naming the format of a refused request; the texture keeps its status,
    // so ImGui asks again next frame.
    private Result Fail(EngineError error, ImTextureFormat? refused = null)
    {
        uint kind = 1u << ((int)error.Kind & 31);
        if ((_loggedKinds & kind) == 0)
        {
            _loggedKinds |= kind;
            log.Warning($"Overlay: a texture request failed with {error.Kind} and is retried each frame; later {error.Kind} failures aren't logged: {error.Message}{(refused is { } format ? $" The request's format: {format}." : string.Empty)}");
        }

        return error;
    }

    private readonly record struct Entry(TextureHandle Texture, BindGroupHandle BindGroup, nint Data, int NextFree);
}
