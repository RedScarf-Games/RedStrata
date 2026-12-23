# 08 — Build, tests and tools

## Build

```
dotnet build RedStrata.slnx
```

- The SDK is .NET 11 (`global.json`), projects target `net10.0`. Shared settings are in `Directory.Build.props`. Warnings are errors.
- Restores are offline.
- `-p:RsAotAnalyzers=true` turns on the AOT analyzers. They need a package that a plain offline restore does not have.
- After adding or removing a project, run `tools/scripts/update-slnx.sh`.

**Release for Windows.** `tools/scripts/publish-windows.ps1` (PowerShell 7) writes one zip each for HelloVoxel, Terraces and Delve to `artifacts/publish-windows/`, with .NET inside. `-App hellovoxel|terraces|delve` picks one. `-FrameworkDependent` leaves .NET out: the archive is small, but the player needs the .NET 10 runtime.

## Android

The projects are in `android/` (`RedStrata.Android.slnx`). They need:

- The .NET Android workload (`dotnet workload install android`).
- The Android SDK with platform 36, named by `ANDROID_HOME`.
- JDK 17 or 21, named by `RS_JDK_HOME`.

Apps are arm64 only. They need Android API 28 and OpenGL ES 3.0.

```
tools/scripts/android.ps1 <command> [-App hellovoxel|delve|terraces] [-Release] [-DebugSign] [-Measure] [-Online] [-Artifacts <dir>] [-Nodes <n>] [-GameArgs "..."]
tools/scripts/android.sh <command> [--app hellovoxel|delve|terraces] [--release] [--debug-sign] [--measure] [--online] [--artifacts <dir>] [--nodes <n>] [-- <game args>]
```

| Command | Does |
| --- | --- |
| `build` | Builds the APK: `artifacts/bin/<Project>/<config>/<id>-Signed.apk` |
| `install` | Installs it on the device |
| `run` | Starts it |
| `test` | Runs it with `--seconds 20 --screenshot shot.png` |
| `logs` | Shows the logcat of the running process |
| `pull` | Copies the exit code, logs and screenshot to `artifacts/sessions/android/` |
| `screenshot` | Captures the screen while the app is in the foreground |

- The default app is `hellovoxel`. The ids are `dev.redstrata.hellovoxel`, `dev.redstrata.delve` and `dev.redstrata.terraces`.
- Delve needs `tools/scripts/build-delve-assets.sh` first. The build of Terraces cooks its own content.
- With several devices, set `ANDROID_SERIAL`.
- A restore is offline and uses only packages that are already on the machine. `-Online` / `--online` restores from the configured NuGet sources, such as nuget.org.
- The default build is Debug. Game arguments need a debuggable build: Debug, or Release with `-Measure`. Never publish a `-Measure` build.

**Signing a release.** Set `RS_ANDROID_KEYSTORE`, `RS_ANDROID_KEY_ALIAS`, `RS_ANDROID_STORE_PASS` and `RS_ANDROID_KEY_PASS`. A Release build without them fails, unless `-DebugSign` / `--debug-sign` signs it with the debug key of the SDK. Keys and passwords never go into the repository.

## Tests

Each module has its own test program built on `tests/RedStrata.Testing`: `[Test]`, `Assert`, `TestRunner`. To add one, copy the shape of `tests/RedStrata.Tests`, which covers Core.

```
dotnet run --project tests/RedStrata.Net.Tests
dotnet run --project tests/RedStrata.Net.Tests -- --filter Handshake
dotnet run --project tests/RedStrata.Net.Tests -- --category slow
dotnet run --project tests/RedStrata.Net.Tests -- --list
```

A plain run skips tests that have a category. `slow` holds long tests. `window` opens real windows on the desktop, so run it only on purpose.

## Dedicated server: `rs-server`

```
dotnet run --project tools/rs-server -- --create-config server.json
dotnet run --project tools/rs-server -- --config server.json
```

`--create-config` writes a commented default config and exits. `--mcp-stdio` serves MCP over stdio and needs `mcp.stdio` in the config. `--run-seconds N` (1..86400) stops the server after a time, for tests.

## Asset cooker: `rs-cook`

```
dotnet run --project tools/rs-cook -- cook <sourceRoot> --out <pak> [--platform desktop|android|switch] [--cache <dir>] [--jobs N] [--compression none|deflate|brotli] [--verbose]
dotnet run --project tools/rs-cook -- list <pak>
dotnet run --project tools/rs-cook -- verify <pak>
dotnet run --project tools/rs-cook -- watch <sourceRoot> --out <pak> [options]
```

It turns PNG, WAV, OTF, TTF and other sources into one `.rspak` file. With `--cache`, only changed files are cooked again.

From code, call `AssetCooker.CookToPak(sourceRoot, pakPath, writeOnErrors, files)` in `RedStrata.Assets.Pipeline`. By default it writes no pak if any asset fails. `rs-cook` passes `writeOnErrors: true`, so its pak holds the assets that succeeded.

### Models (`.glb`)

A glTF 2.0 binary file is cooked into a `MeshAsset` (`assets.Load<MeshAsset>("models/house.glb")`): vertices, indices, submeshes, collision boxes, bounds and at most one texture. Everything has to be inside the `.glb`.

**Supported**

- Triangles, indexed or not.
- Positions, normals, one uv set (`TEXCOORD_0`) and vertex colours (`COLOR_0`). Without normals the cooker computes flat ones.
- Node transforms, baked into the vertices. A mirrored transform keeps the faces outwards. A node scaled to zero on all axes hides itself and its children. The default scene is cooked.
- Materials: the base colour factor (baked into the vertex colours) and the base colour texture. Each material becomes a submesh. Metalness, roughness, normal and other maps are ignored.
- One texture per file: a PNG inside the file, also with `KHR_texture_transform`.

**Refused**, with the file and the reason:

- Skins, animations, morph targets, sparse accessors, other primitive modes.
- Buffers or images by URI, more than one buffer, required extensions other than `KHR_texture_transform`.
- JPEG and other image formats than PNG, and two different base colour textures.
- Alpha mode `BLEND`, a base colour texture on another uv set, or a texture that only an extension gives. These three count only for materials that a node places.
- Values that are not finite, singular node transforms, and a file with nothing to draw.

**Limits** per file: 1,000,000 vertices, 4,000,000 indices, 256 submeshes (255 materials and the default), 256 solids, a texture of 4096 x 4096, material names of 256 bytes, 10,000 nodes, 64 levels of nodes.

**Alpha.** `OPAQUE` sets the vertex alpha to 255. `MASK` gives the submesh an alpha cutoff: a pixel is drawn when texture alpha times vertex alpha reaches it. When no textured submesh has a cutoff, the alpha of the texture is set to 255.

**Double-sided** materials mark their submesh. The renderer draws it without culling and turns the normal on back faces; the vertices are stored once.

**uv** is two floats with the origin at the top left, stored as in the source after the texture transform. Without a texture it is 0. Textures repeat: a sampler that clamps or mirrors is accepted only when the uv that uses it stays within 0..1.

**Solids.** A node whose name starts with `solid:` (lower case) is not drawn. Its mesh, after all transforms, gives one box along the axes in `MeshAsset.Solids`, in the coordinates of the model. A game moves the boxes to where it puts the model, for example into a `SolidSet`; it has to turn them itself when it turns the model.

- The mesh has to be such a box: every vertex at one of the 8 corners (to 1 mm), all 6 sides closed, no triangle through the inside, at most 128 triangles, each size over 2 mm. A cube that is moved, scaled, mirrored or turned by quarter turns passes. The bounding box is not used instead, because a turned wall or a ramp would silently block far more than what is seen.
- Only positions and indices of a solid are read: it needs no material, normals or uv.
- The rule is for the node itself. Its children follow their own names, and a `solid:` node without a mesh gives nothing.
- A file with only solids is refused. Solids are not part of the bounds.

## MCP server

`RedStrata.Mcp` lets AI tools inspect a running server through the Model Context Protocol, over stdio or loopback HTTP (port 7420).

- It is off unless the config enables it.
- The tools are `engine.*` (info, metrics, garbage collector) and `world.*` (cells, columns, chunks, regions, raycasts, edits). Each one is marked read-only or destructive.
- Calls that touch the world run on the thread that owns it.

## Other tools

| Tool | Purpose |
| --- | --- |
| `gl-smoke` | Opens a window and prints the OpenGL version (`--seconds N`) |
| `delve-assetgen` | Generates and cooks the assets of Delve. Run it with `bash tools/scripts/build-delve-assets.sh` |
