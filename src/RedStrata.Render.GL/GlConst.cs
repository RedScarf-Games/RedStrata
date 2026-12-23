namespace RedStrata.Render.GL;

/// <summary>OpenGL 3.3 core enumerants used by the renderer.</summary>
public static class GlConst
{
    /// <summary>GL_ARRAY_BUFFER.</summary>
    public const uint ArrayBuffer = 0x8892;
    /// <summary>GL_ELEMENT_ARRAY_BUFFER.</summary>
    public const uint ElementArrayBuffer = 0x8893;
    /// <summary>GL_STATIC_DRAW.</summary>
    public const uint StaticDraw = 0x88E4;
    /// <summary>GL_DYNAMIC_DRAW.</summary>
    public const uint DynamicDraw = 0x88E8;
    /// <summary>GL_STREAM_DRAW.</summary>
    public const uint StreamDraw = 0x88E0;

    /// <summary>GL_BYTE.</summary>
    public const uint Byte = 0x1400;
    /// <summary>GL_UNSIGNED_BYTE.</summary>
    public const uint UnsignedByte = 0x1401;
    /// <summary>GL_SHORT.</summary>
    public const uint Short = 0x1402;
    /// <summary>GL_UNSIGNED_INT.</summary>
    public const uint UnsignedInt = 0x1405;
    /// <summary>GL_FLOAT.</summary>
    public const uint Float = 0x1406;

    /// <summary>GL_LINES.</summary>
    public const uint Lines = 0x0001;
    /// <summary>GL_TRIANGLES.</summary>
    public const uint Triangles = 0x0004;

    /// <summary>GL_DEPTH_TEST.</summary>
    public const uint DepthTest = 0x0B71;
    /// <summary>GL_CULL_FACE.</summary>
    public const uint CullFace = 0x0B44;
    /// <summary>GL_BLEND.</summary>
    public const uint Blend = 0x0BE2;
    /// <summary>GL_LESS.</summary>
    public const uint Less = 0x0201;
    /// <summary>GL_LEQUAL.</summary>
    public const uint LEqual = 0x0203;
    /// <summary>GL_BACK.</summary>
    public const uint Back = 0x0405;
    /// <summary>GL_SRC_ALPHA.</summary>
    public const uint SrcAlpha = 0x0302;
    /// <summary>GL_ONE, a blend factor.</summary>
    public const uint One = 1;
    /// <summary>GL_ONE_MINUS_SRC_ALPHA.</summary>
    public const uint OneMinusSrcAlpha = 0x0303;

    /// <summary>GL_COLOR_BUFFER_BIT.</summary>
    public const uint ColorBufferBit = 0x4000;
    /// <summary>GL_DEPTH_BUFFER_BIT.</summary>
    public const uint DepthBufferBit = 0x0100;

    /// <summary>GL_VERTEX_SHADER.</summary>
    public const uint VertexShader = 0x8B31;
    /// <summary>GL_FRAGMENT_SHADER.</summary>
    public const uint FragmentShader = 0x8B30;
    /// <summary>GL_COMPILE_STATUS.</summary>
    public const uint CompileStatus = 0x8B81;
    /// <summary>GL_LINK_STATUS.</summary>
    public const uint LinkStatus = 0x8B82;
    public const uint ActiveUniforms = 0x8B86;
    public const uint Int = 0x1404;
    public const uint Bool = 0x8B56;
    public const uint FloatVec2 = 0x8B50;
    public const uint FloatVec3 = 0x8B51;
    public const uint FloatVec4 = 0x8B52;

    /// <summary>GL_TEXTURE_2D.</summary>
    public const uint Texture2D = 0x0DE1;
    /// <summary>GL_TEXTURE0.</summary>
    public const uint Texture0 = 0x84C0;
    /// <summary>GL_RED.</summary>
    public const uint Red = 0x1903;
    /// <summary>GL_NEAREST.</summary>
    public const int Nearest = 0x2600;
    /// <summary>GL_TEXTURE_MAG_FILTER.</summary>
    public const uint TextureMagFilter = 0x2800;
    /// <summary>GL_TEXTURE_MIN_FILTER.</summary>
    public const uint TextureMinFilter = 0x2801;
    /// <summary>GL_TEXTURE_WRAP_S.</summary>
    public const uint TextureWrapS = 0x2802;
    /// <summary>GL_TEXTURE_WRAP_T.</summary>
    public const uint TextureWrapT = 0x2803;
    /// <summary>GL_CLAMP_TO_EDGE.</summary>
    public const int ClampToEdge = 0x812F;
    /// <summary>GL_UNPACK_ALIGNMENT.</summary>
    public const uint UnpackAlignment = 0x0CF5;

    /// <summary>GL_TEXTURE_2D_ARRAY.</summary>
    public const uint Texture2DArray = 0x8C1A;
    /// <summary>GL_R8.</summary>
    public const int R8 = 0x8229;
    /// <summary>GL_RGBA8.</summary>
    public const int Rgba8 = 0x8058;
    /// <summary>GL_RGBA.</summary>
    public const uint Rgba = 0x1908;
    /// <summary>GL_NEAREST_MIPMAP_LINEAR.</summary>
    public const int NearestMipmapLinear = 0x2702;
    /// <summary>GL_REPEAT.</summary>
    public const int Repeat = 0x2901;
    /// <summary>GL_TEXTURE_BASE_LEVEL.</summary>
    public const uint TextureBaseLevel = 0x813C;
    /// <summary>GL_TEXTURE_MAX_LEVEL.</summary>
    public const uint TextureMaxLevel = 0x813D;
    /// <summary>GL_UNSIGNED_SHORT.</summary>
    public const uint UnsignedShort = 0x1403;
    /// <summary>GL_POLYGON_OFFSET_FILL.</summary>
    public const uint PolygonOffsetFill = 0x8037;
    /// <summary>GL_SCISSOR_TEST.</summary>
    public const uint ScissorTest = 0x0C11;
    /// <summary>GL_LINEAR.</summary>
    public const int Linear = 0x2601;

    /// <summary>GL_FRAMEBUFFER.</summary>
    public const uint Framebuffer = 0x8D40;
    /// <summary>GL_READ_FRAMEBUFFER.</summary>
    public const uint ReadFramebuffer = 0x8CA8;
    /// <summary>GL_DRAW_FRAMEBUFFER.</summary>
    public const uint DrawFramebuffer = 0x8CA9;
    /// <summary>GL_DRAW_FRAMEBUFFER_BINDING.</summary>
    public const uint DrawFramebufferBinding = 0x8CA6;
    /// <summary>GL_READ_FRAMEBUFFER_BINDING.</summary>
    public const uint ReadFramebufferBinding = 0x8CAA;
    /// <summary>GL_FRAMEBUFFER_COMPLETE.</summary>
    public const uint FramebufferComplete = 0x8CD5;
    /// <summary>GL_RENDERBUFFER.</summary>
    public const uint Renderbuffer = 0x8D41;
    /// <summary>GL_COLOR_ATTACHMENT0.</summary>
    public const uint ColorAttachment0 = 0x8CE0;
    /// <summary>GL_DEPTH_ATTACHMENT.</summary>
    public const uint DepthAttachment = 0x8D00;
    /// <summary>GL_DEPTH_COMPONENT24.</summary>
    public const uint DepthComponent24 = 0x81A6;
    /// <summary>GL_MAX_TEXTURE_SIZE.</summary>
    public const uint MaxTextureSize = 0x0D33;
    /// <summary>GL_MAX_RENDERBUFFER_SIZE.</summary>
    public const uint MaxRenderbufferSize = 0x84E8;
    /// <summary>GL_MAX_SAMPLES.</summary>
    public const uint MaxSamples = 0x8D57;
    /// <summary>GL_VIEWPORT, for queries.</summary>
    public const uint ViewportRect = 0x0BA2;
    /// <summary>GL_TEXTURE_BINDING_2D.</summary>
    public const uint TextureBinding2D = 0x8069;
    /// <summary>GL_RENDERBUFFER_BINDING.</summary>
    public const uint RenderbufferBinding = 0x8CA7;
}
