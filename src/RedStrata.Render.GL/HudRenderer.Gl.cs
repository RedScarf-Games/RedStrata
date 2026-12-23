namespace RedStrata.Render.GL;

public sealed unsafe partial class HudRenderer
{
    private const uint GL_R8_FORMAT = 0x8229;
    private const uint SrcAlpha = 0x0302;
    private const uint OneMinusSrcAlpha = 0x0303;
    private const uint GL_UNPACK_ALIGNMENT = 0x0CF5;

    internal const string VertexSource =
        "layout(location = 0) in vec2 pos;\n" +
        "layout(location = 1) in vec2 uv;\n" +
        "layout(location = 2) in vec4 col;\n" +
        "layout(location = 3) in float layer;\n" +
        "uniform mat4 proj;\n" +
        "out vec2 vUv;\n" +
        "out vec4 vCol;\n" +
        "flat out float vLayer;\n" +
        "void main() {\n" +
        "    vUv = uv;\n" +
        "    vLayer = layer;\n" +
        "    vCol = col;\n" +
        "    gl_Position = proj * vec4(pos, 0.0, 1.0);\n" +
        "}\n";

    internal const string FragmentSource =
        "in vec2 vUv;\n" +
        "in vec4 vCol;\n" +
        "flat in float vLayer;\n" +
        "uniform sampler2D atlas;\n" +
        "uniform sampler2DArray sprites;\n" +
        "uniform sampler2D glyphs;\n" +
        "out vec4 outColor;\n" +
        "void main() {\n" +
        "    if (vUv.x < 0.0) { outColor = vCol; return; }\n" +
        "    if (vLayer >= 0.0) { outColor = vCol * texture(sprites, vec3(vUv, vLayer)); return; }\n" +
        "    float a = vLayer < -1.5 ? texture(glyphs, vUv).r : texture(atlas, vUv).r;\n" +
        "    outColor = vec4(vCol.rgb, vCol.a * a);\n" +
        "}\n";

    private uint _vao;
    private uint _vbo;
    private uint _atlas;
    private ShaderProgram _program = null!;

    private void CreateBuffersAndAtlas()
    {
        uint vao;
        _gl.GenVertexArrays(1, &vao);
        _vao = vao;
        _gl.BindVertexArray(_vao);

        uint vbo;
        _gl.GenBuffers(1, &vbo);
        _vbo = vbo;
        _gl.BindBuffer(GlConst.ArrayBuffer, _vbo);
        _gl.BufferData(GlConst.ArrayBuffer, 0, null, GlConst.StreamDraw);

        const int stride = 36;
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, GlConst.Float, 0, stride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 2, GlConst.Float, 0, stride, (void*)8);
        _gl.EnableVertexAttribArray(2);
        _gl.VertexAttribPointer(2, 4, GlConst.Float, 0, stride, (void*)16);
        _gl.EnableVertexAttribArray(3);
        _gl.VertexAttribPointer(3, 1, GlConst.Float, 0, stride, (void*)32);
        _gl.BindVertexArray(0);

        CreateAtlas();
    }

    private void CreateAtlas()
    {
        byte[] pixels = HudVertices.BuildAtlasPixels();
        fixed (byte* p = pixels)
        {
            _atlas = CreateAlphaTexture(HudVertices.AtlasWidth, HudVertices.AtlasHeight, p);
        }
    }

    /// <summary>A one-channel texture without filtering. <paramref name="pixels"/> may be null.</summary>
    private uint CreateAlphaTexture(int width, int height, byte* pixels)
    {
        uint tex;
        _gl.GenTextures(1, &tex);
        _gl.PixelStorei(GL_UNPACK_ALIGNMENT, 1);
        _gl.BindTexture(GlConst.Texture2D, tex);
        _gl.TexParameteri(GlConst.Texture2D, GlConst.TextureMinFilter, GlConst.Nearest);
        _gl.TexParameteri(GlConst.Texture2D, GlConst.TextureMagFilter, GlConst.Nearest);
        _gl.TexParameteri(GlConst.Texture2D, GlConst.TextureWrapS, GlConst.ClampToEdge);
        _gl.TexParameteri(GlConst.Texture2D, GlConst.TextureWrapT, GlConst.ClampToEdge);
        _gl.TexImage2D(GlConst.Texture2D, 0, (int)GL_R8_FORMAT, width, height, 0, GlConst.Red, GlConst.UnsignedByte, pixels);
        _gl.BindTexture(GlConst.Texture2D, 0);
        return tex;
    }
}
