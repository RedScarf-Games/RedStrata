# 07 — Client

`GameApp` owns the window and the frame loop, `WorldView` draws the world. [09](09-game-api.md) describes how a game uses them. This document covers the parts below.

## Platform

`RedStrata.Platform` holds `GamePlatform` and the interfaces. A window implements `IGameWindow` and what the system has of `IDesktopWindow`, `IDisplayWindow`, `ISuspendableWindow`, `ITouchWindow` and `IGamepadWindow`. Sound, fonts and clipboard are `IAudioOutput`, `IFontRasterizer` and `IClipboard`.

| Target | State |
| --- | --- |
| Windows x64 | `RedStrata.Platform.Win32`: window, keyboard, raw mouse, clipboard, fonts, winmm audio, OpenGL 3.3 core. System libraries only |
| Android arm64 | `android/RedStrata.Platform.Android` on top of `RedStrata.Platform.Mobile`: window, touch, keyboard, lifecycle, clipboard, fonts, audio, assets, OpenGL ES 3.0 |
| Linux x64 | No platform layer |
| Nintendo Switch | No platform layer in this repository. Console code belongs to a restricted repository |

`RedStrata.Platform.Mobile` holds what a mobile window needs and does not depend on the system. The system layer gives it the surface (`IMobileSurface`), input and lifecycle calls.

## Rendering

`RedStrata.Render.GL` runs on OpenGL 3.3 core and OpenGL ES 3.0 with the same shader sources. [09](09-game-api.md#rendering) tells how a game uses it.

| Class | Draws |
| --- | --- |
| `VoxelRenderer` | Sections: cubes, surface lists of smooth land, translucent cubes, block outline and overlay |
| `SurfaceRenderer`, `GpuSurfaceMesh` | Surface vertices with a scale and any origin, for land that is not a section |
| `MeshRenderer`, `StaticMesh` | Many instances of a triangle mesh |
| `LineRenderer` | Line segments in the world, one pixel wide, and outlines of rectangles of columns |
| `EntityRenderer`, `CuboidModel` | Models made of cuboids |
| `SkyRenderer` | Sky gradient, sun and moon |
| `HudRenderer` | 2D quads and text |

- `SurfaceMaterial` is the look of surface lists, surface meshes and static meshes: GLSL of the game between the light and the fog of the engine.
- Positions are `double`. Everything is moved relative to the eye before it reaches the graphics card.
- Every class that owns OpenGL objects is registered in its `GlApi`. When the context is replaced, `GlApi.RestoreResources` creates the objects again with their content, so `StaticMesh` and `GpuSurfaceMesh` keep a copy of their data.
- A program has a `discard` only when its material can drop pixels. A `discard` costs performance on the tile based GPUs of phones.
- The camera's near plane is 0.05 m and the far plane 512 m unless the camera says otherwise. `FarPass` draws land beyond that.
- `RenderTarget` is an off-screen RGBA8 texture with depth. Its first row is the bottom one.
- There are no shadows and no post-processing. Meshes are not animated.
- A material of `SurfaceMaterial.Transparent` blends what `SurfaceRenderer` and `MeshRenderer` draw with it, by the alpha of its shader: depth test on, depth writes off, the meshes or instances of one `Draw` from the farthest centre to the nearest. Nothing is sorted across calls or inside a mesh, and it cannot be the material of sections. The game draws in this order: sky; the far pass with its opaque things and then its transparent ones; `VoxelRenderer.Render(clear: false)`, which ends with its own water; the game's other opaque things; its transparent materials. So a transparent thing behind the water of the sections looks as if it were in front. In a parallel view both ranges share the depth: draw far transparent things in a second `FarPass` after the opaque near ones.

## Meshing

`SectionMesher` builds one mesh per 16³ section: hidden faces are removed, equal faces merged, ambient occlusion added. A vertex is 8 bytes ([VertexFormat.md](../src/RedStrata.Meshing/VertexFormat.md)).

The main thread copies a section into a `SectionInput`, a worker builds the mesh, and the main thread uploads it. The old mesh stays visible until the new one is ready.

An edit at the border of a section also changes the faces of its neighbours. All sections that are connected by such edits are read in one update, built, and shown in one frame, so there is no gap between a new mesh and an old one. Edits that come in the meantime form the next group.

- A group is not divided by the time limits. A brush of 7 m changes 2 sections of open land, one of 64 m about 60 and one of 128 m about 250. On a PC the update that shows them takes 1, 4 and 6 ms.
- A group has at most 256 sections. A larger edit is shown in parts, and gaps between the parts can be seen for some frames.
- A group waits up to a second for a neighbour whose surroundings are not ready, and then goes on without it.

`SectionMesher` draws whole cubes. Cells with the mode `VoxelRenderMode.Surface`, which is the default look of `Layered` materials, go to an `ISurfaceMesher` in the same job:

- The built-in `SteppedMesher` draws the land up to its fill: a top at that height, and sides down to the height of the neighbour. A full cell looks the same as in the cube mesh.
- It draws land of a `Smooth` material as slopes. Every height comes from [`SmoothLand`](03-world.md#smooth-land), so what is seen is what rays and bodies meet. Around a corner the columns that `SmoothLand` joins are one piece of land. All its cells give the corner the same normal, light and occlusion, also across the border of a section. Between two pieces is a wall, and each has a shading of its own. Walls get darker towards the ground without steps from cell to cell. Flat smooth land merges like stepped land; a slope is one quad per cell.
- A full cube draws its side next to smooth land even if that cell is full, because the edge of the land can be lower than the cell.
- Slopes meet in the same points and need no overlap. Between two pieces of land, beside other content and at the border of a section, a strip of 1/256 m goes on beyond the edge. A surface mesh can reach 1 m above and below its section, and `VoxelRenderer` allows for that when it leaves out what is not in the picture.
- A corner that four cells share is computed once. So on hills slopes take at most a quarter longer than steps, about 0.2 ms for the surface part of a section on a PC, with less than half as many quads. On steep land full of cliffs it is about 0.6 ms.
- The quads of steps overlap by 1/256 m. Without that, single pixels of the sky show between merged quads. The vertices of cubes are whole metres, so there the vertex shader pushes the corners outward, by 1/64 of a pixel on a graphics card with the usual 8 subpixel bits and 1/8 at most. The texture stretches by as much. Translucent faces and crossed planes have no overlap, because its pixels would be blended twice or serve no purpose.
- Its result is a third list next to the opaque and the translucent one, with 16 bytes per vertex and positions in 1/256 m. `VoxelRenderer` draws it with a `SurfaceMaterial`.
- A section without such cells does not call the mesher.

## Light

`VoxelLightField` computes sky and block light from 0 to 15. `ColumnStreamer` runs it on workers and keeps the columns around the viewer ready. The mesher reads light through `IVoxelLightQuery` and averages it at the corners. A cell that land fills only partly lets light through, so that the sides of steps are lit. An object in it counts as it would without the land.

## Far land

`FarTerrain` shows the natural land beyond the `WorldView`, by default up to 4 km away. A game that does not create one pays nothing.

- **Tiles.** The land is a quadtree of square tiles, 64 m wide or a power of two of that, with 32 x 32 quads each. A tile is at most as wide as its distance divided by `Detail`. Low priority jobs sample the `IBaseField` and make the mesh. The main thread only uploads it, within `UpdateMs` and `UploadBytes` per update.
- **Content.** Heights and looks are those that the near land has at the sampled columns. On smooth land the points of tiles whose points are 2, 4 or 8 m apart have the height of the corner there. These are the tiles that meet the near land, unless it reaches about 450 m. That reads four columns for each point, so sampling such a tile takes four times as long. Coarser tiles take the height of one column. Fluid is drawn as opaque land. Caves, blocks and objects are not drawn.
- **No gaps.** Walls go down from every tile edge to the bottom of the world, so neighbours may have any resolution. An old tile stays until its replacements cover all of its place, and no place is drawn twice.
- **Border.** Where the view shows a chunk column with all its sections, the far mesh has a hole with walls around it and a floor at the bottom of the world. So far land never sticks out of land that was dug away. The outermost ring of chunks that the view still keeps goes with the next chunk that the viewer passes, so the far land is already filled there: both lands are in that ring, and far land can stick out of a pit there. With this, normal motion needs only work within the budget. If the near land goes without this notice (a jump, a lost context, `UnloadMargin` 0), the hole is filled in the same update without a budget. New holes are cut within the budget, up to 0.1 s later per tile.
- **Cost.** 4 km at the default `Detail` of 1.25 are about 160 tiles: 11 MB on the graphics card and 16 MB of ordinary memory. At 1.5 they are about 230, at 2 about 330. While nothing moves, an update does no work and allocates nothing.

Limits:

- In tiles of 1024 m and more a hole consists of quads of several chunks, and one is cut only when the near land covers all of it. At the edge of a view of more than 64 chunks both lands can therefore be in one place.
- Under a shaft that is open to the sky and deeper than 256 m, a bottom thinner than 16 m can be missed.

## Audio

`AudioMixer` mixes buses on its own thread and writes to an `IAudioOutput`. Game code sends commands through a single-producer queue. Games use it through `SoundSystem` and `MusicPlayer`.

## UI and input

`RedStrata.UI` draws immediate-mode widgets through `HudRenderer`. `InputMap` binds keys and mouse buttons to actions in code. Touch controls press the same keys and buttons ([09](09-game-api.md)). `IGamepadWindow` has no implementation, so gamepads do not work.

Text has no kerning, ligatures, right-to-left order or colour glyphs, and fonts are not hinted. WOFF and CFF2 files are refused.
