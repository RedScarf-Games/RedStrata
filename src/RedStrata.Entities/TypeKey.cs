using RedStrata.Core.Determinism;

namespace RedStrata.Entities;

/// <summary>
/// Process-independent identity of a component type: a hash of its full name. Unlike <see cref="TypeIndex{T}"/>
/// it does not depend on registration order, so it is safe to fold into state hashes.
/// </summary>
internal static class TypeKey<T> where T : unmanaged
{
    /// <summary>Stable key of <typeparamref name="T"/>.</summary>
    internal static readonly ulong Value = Hash64.Of(typeof(T).FullName ?? typeof(T).Name);
}
