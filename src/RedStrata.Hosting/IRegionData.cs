using System;
using RedStrata.Core.Mathematics;
using RedStrata.Core.Serialization;

namespace RedStrata.Hosting;

/// <summary>
/// Data that the game keeps for each region and that is saved with it, for example a map of soil quality. It is written in the
/// same commit as the land and the entities of the region. For a single thing at a place use an entity.
/// </summary>
/// <remarks>
/// All calls come on the owner thread of the world. Call <see cref="HostedWorld.MarkRegionChanged"/> after a change, or it is
/// saved only when something else in the region changes. <see cref="HostedWorld.RegionLoaded"/> tells that a region is there, also
/// one without stored data, and <see cref="Unload"/> that its data must go.
/// <para>
/// <see cref="Key"/>, <see cref="Version"/> and <see cref="MaxBytes"/> are read once, when the world opens. A region holds data
/// of at most 64 keys, those in its file that nobody registered included. Everything stored for a region, with its land and its
/// entities, takes at most 64 MiB. A region above one of these limits is not saved and stays in memory.
/// </para>
/// </remarks>
public interface IRegionData
{
    /// <summary>
    /// Name under which the data is stored: 1 to 64 visible ASCII characters. It must never change. Data of a key that is not
    /// registered stays in the file.
    /// </summary>
    string Key { get; }

    /// <summary>
    /// Version of what <see cref="Write"/> writes. A region with a newer version is not loaded and never overwritten, so an older
    /// game cannot spoil it.
    /// </summary>
    ushort Version { get; }

    /// <summary>
    /// Most bytes for one region, at most 16 MiB. More make the region impossible to save, or damaged when read. All kinds share
    /// the 64 MiB of the whole region.
    /// </summary>
    int MaxBytes { get; }

    /// <summary>
    /// The world is open, and no region is loaded yet. The object is made before the world, so it takes from here what it needs, for
    /// example <see cref="HostedWorld.MarkRegionChanged"/>. Called once for each world that opens with this object.
    /// </summary>
    void Attach(HostedWorld world)
    {
    }

    /// <summary>
    /// Forgets the data of a region. It left memory and is saved, or it turned out to be damaged. Also comes when there was no
    /// data or no <see cref="Read"/>. Must not edit, load or save. Not called when the world closes.
    /// </summary>
    /// <remarks>
    /// Of a region that leaves memory the entities are still there; of a damaged one they may be gone. <see cref="World.Fluids.IFluidRule.RegionUnloaded"/> follows directly, also for the same object if it
    /// is both, then the entities go, and <see cref="HostedWorld.RegionUnloaded"/> comes last.
    /// </remarks>
    void Unload(RegionPos region)
    {
    }

    /// <summary>
    /// Writes the data of a region in memory. False when there is nothing to store. It changes nothing and is called for every
    /// save of the region. When it throws, the region is not saved and is tried again later.
    /// </summary>
    bool Write(RegionPos region, ByteWriter output);

    /// <summary>
    /// Takes over the stored data of a region that is loading. The land and the entities of the region are there, but edits that
    /// waited for it and its fluid levels are not. When it throws, the region counts as damaged, and
    /// <see cref="Unload"/> and <see cref="HostedWorld.RegionUnloaded"/> follow. After converting an older version, call
    /// <see cref="HostedWorld.MarkRegionChanged"/> for this region here, and the next save writes the new version.
    /// </summary>
    /// <param name="region">The region.</param>
    /// <param name="version">Version of the data, never above <see cref="Version"/>.</param>
    /// <param name="data">What <see cref="Write"/> wrote. Valid during the call.</param>
    void Read(RegionPos region, ushort version, ReadOnlySpan<byte> data);
}
