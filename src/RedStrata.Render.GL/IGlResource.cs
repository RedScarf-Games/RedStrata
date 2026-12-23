namespace RedStrata.Render.GL;

/// <summary>
/// An object that owns OpenGL names and can make them again after the context was lost. A game implements it for its own buffers, textures and
/// programs and hands it to <see cref="GlApi.Register"/>. The renderers, <see cref="ShaderProgram"/> and <see cref="GlTextureArray"/> already do.
/// </summary>
/// <remarks>
/// <para>Thread: like every call of <see cref="GlApi"/>, only on the thread where the context is current.</para>
/// <para>Making: <see cref="GlApi.Register"/> calls nothing. Make the names first (calling <see cref="Create"/> yourself is fine), then register.</para>
/// <para>Context loss: once a new context is current, <see cref="GlApi.RestoreResources"/> calls <see cref="Forget"/> on every registered object, then
/// <see cref="Create"/> on every one. Both in the order of registration, so <see cref="Create"/> may use objects registered earlier.</para>
/// <para>Disposal: the owner disposes the object, <see cref="GlApi"/> never does. It calls <see cref="GlApi.Unregister"/> and then deletes its names.
/// Neither is allowed from <see cref="Forget"/> or <see cref="Create"/>.</para>
/// </remarks>
public interface IGlResource
{
    /// <summary>
    /// Makes new names on the current context and fills them as far as the content is known. An exception stops the restore and leaves the objects
    /// unusable.
    /// </summary>
    void Create(GlApi gl);

    /// <summary>The old context and all names in it are gone. Drops them without any OpenGL call: deleting them could delete new objects.</summary>
    void Forget();
}
