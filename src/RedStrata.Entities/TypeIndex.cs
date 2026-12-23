using System.Threading;

namespace RedStrata.Entities;

/// <summary>Process-wide allocator of component type indices.</summary>
/// <remarks>
/// Documented exception to the no-mutable-statics rule: one monotonic counter shared by every
/// world in the process, so a component type has the same index in all worlds. It is written
/// only through <see cref="Interlocked"/> the first time a type is used.
/// </remarks>
public static class TypeIndexAllocator
{
    private static int _next;

    /// <summary>Number of type indices allocated so far in this process.</summary>
    public static int Count => Volatile.Read(ref _next);

    internal static int Allocate() => Interlocked.Increment(ref _next) - 1;
}

/// <summary>Process-wide index of component type <typeparamref name="T"/>.</summary>
public static class TypeIndex<T> where T : unmanaged
{
    /// <summary>Index allocated on first use; stable for the life of the process.</summary>
    public static readonly int Value = TypeIndexAllocator.Allocate();
}
