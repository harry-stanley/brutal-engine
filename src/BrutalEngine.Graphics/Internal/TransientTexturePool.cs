using System;
using System.Diagnostics;
using BrutalEngine.Core;

namespace BrutalEngine.Graphics.Internal;

/// <summary>
/// A device's transient render targets (docs/design/graphics.md section 10, "Transient render targets"): the textures it
/// created for <see cref="CommandList.CreateTransientTexture"/>, keyed by their whole description, each with the handles
/// it was handed out under in the open frame.
/// </summary>
/// <remarks>
/// <para>
/// An entry is free when it has no handles. The open frame hands an entry out by giving it handles and stamping its
/// frame number, and the frame's end takes the handles back, so each entry goes to at most one caller per frame. A free
/// entry is handed out again only once its last frame has completed (the device waited for that frame's slot), so a
/// frame still in flight never shares a texture with the open one: in steady state the pool holds up to one texture per
/// description, request and frame in flight. Entries stay until <see cref="Clear"/>: the pool
/// never shrinks, and its backend objects are its owner's to destroy or discard.
/// </para>
/// <para>
/// Not to be confused with transient buffer allocations (<see cref="TransientAllocation"/>), which come from the upload
/// ring. Not thread-safe: the device's owner thread only. Allocates only when it's created and in
/// <see cref="ReserveOne"/>, when the entry array grows.
/// </para>
/// </remarks>
internal sealed class TransientTexturePool
{
    private Entry[] _entries = new Entry[4];

    /// <summary>Creates an empty pool, with the description comparison <see cref="FindFree"/> makes already warm.</summary>
    /// <remarks>
    /// The record's compiler-generated <c>==</c> compares each field through <c>EqualityComparer&lt;T&gt;.Default</c>,
    /// which the runtime creates on first use, once per process: <c>EnumEqualityComparer</c> for
    /// <see cref="TextureFormat"/> and <see cref="TextureUsage"/>, 88 bytes each with the arrays the runtime builds them
    /// with. Unoptimised (tier-0) code calls that getter, so without this the first frame that finds a pooled texture to
    /// reuse allocated those bytes. Comparing two equal descriptions here reaches every field's comparer once, at
    /// device creation.
    /// </remarks>
    internal TransientTexturePool() => _ = default(TextureDescription) == default(TextureDescription);

    /// <summary>The number of pooled textures, free or handed out.</summary>
    internal int Count { get; private set; }

    /// <summary>The pooled textures, oldest first, by reference; valid until the next <see cref="ReserveOne"/>.</summary>
    internal Span<Entry> Entries => _entries.AsSpan(0, Count);

    /// <summary>Makes room for one more texture, so the next <see cref="Add"/> can't fail.</summary>
    /// <exception cref="OutOfMemoryException">The entry array couldn't grow; nothing changed.</exception>
    internal void ReserveOne()
    {
        if (Count == _entries.Length)
        {
            Array.Resize(ref _entries, _entries.Length * 2);
        }
    }

    /// <summary>
    /// Finds a free texture whose description equals <paramref name="description"/>, every field included, and whose
    /// last frame has completed, so no frame in flight can still use it.
    /// </summary>
    /// <param name="description">The description to match.</param>
    /// <param name="completedFrame">The newest frame whose GPU work has completed; -1 before any.</param>
    /// <returns>The entry's index; -1 when no free entry matches.</returns>
    /// <remarks>Allocates nothing.</remarks>
    internal int FindFree(in TextureDescription description, long completedFrame)
    {
        for (int i = 0; i < Count; i++)
        {
            if (_entries[i].Texture.IsNull && _entries[i].LastFrame <= completedFrame && _entries[i].Description == description)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Pools a texture the device just created, free; room must have been reserved.</summary>
    /// <param name="description">The description it was created from.</param>
    /// <param name="textureId">Its backend id.</param>
    /// <param name="viewId">Its default view's backend id.</param>
    /// <returns>The new entry's index.</returns>
    internal int Add(in TextureDescription description, ulong textureId, ulong viewId)
    {
        Debug.Assert(Count < _entries.Length, "ReserveOne comes first.");
        _entries[Count] = new Entry { Description = description, TextureId = textureId, ViewId = viewId };
        return Count++;
    }

    /// <summary>Forgets every texture without destroying anything: a recovery, whose old backend device owned them.</summary>
    internal void Clear()
    {
        Array.Clear(_entries, 0, Count);
        Count = 0;
    }

    /// <summary>One pooled texture.</summary>
    internal struct Entry
    {
        /// <summary>The description it was created from: the pool's key.</summary>
        public TextureDescription Description;

        /// <summary>Its backend id.</summary>
        public ulong TextureId;

        /// <summary>Its default view's backend id.</summary>
        public ulong ViewId;

        /// <summary>The number of the last frame it was handed out to.</summary>
        public long LastFrame;

        /// <summary>The handle the open frame handed it out under; null while free.</summary>
        public Handle Texture;

        /// <summary>Its default view's handle in the open frame; null while free.</summary>
        public Handle View;
    }
}
