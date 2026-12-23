# 03 — World

## Units

| Unit | Size |
| --- | --- |
| Cell (`Int3`) | 1 m cube |
| Chunk (`ChunkPos`) | 16 × 16 columns, full height |
| Section | 16 cells high, one part of a chunk |
| Region (`RegionPos`) | 8 × 8 chunks = 128 m. The unit of saving and loading |
| `Fixed` | 1/256 m, for surface heights |

`WorldLayout(minY, maxY)` sets the height of a world. Both values are multiples of 16. Entity positions are `Double3`. Negative coordinates use floor division.

## Layers

A cell is resolved from the top layer down:

| Layer | Holds | Stored |
| --- | --- | --- |
| Objects | Entities that occupy cells (`CellIndex`) | with entities |
| Blocks | `BlockSection`: 16³ cells with a palette, allocated where something is placed | yes |
| Terrain overlay | `ColumnOverlay`: edited columns as `TerrainSpan`s | yes |
| Base field | The generator's output, a pure function of seed and position | never |

A `TerrainSpan` has a top, a bottom, a material, a fluid and a fill. Tops and bottoms are whole metres. A column without an overlay shows the base field, and `RevertColumn` removes the overlay. So does a `SetColumn` or a `SetSurface` that gives the column its generated land back: such a column is not stored.

`CellEdited` reports every changed cell, also when an object is added or removed. Land put on a partly filled cell changes two cells, and both are reported. `SetColumn` and `RevertColumn` raise `ColumnEdited` once instead, with the range of cells that changed. A write that changes nothing raises neither. In a `HostedWorld` both mark the region for the next save and wake the fluid next to the change.

`IVoxelQuery` reads all layers together: cells, column spans, raycasts and collision boxes. `IVoxelWriter` edits and is used only on the thread that owns the world. `ChangeJournal` collects the changed chunks and regions.

## Partly filled cells

Land made of a material with `MaterialFlags.Layered`, such as sand or snow, can end inside a cell. `Fill` is the height of the land in its top cell in 1/256 m. 0 is a full cell, so a game without layered materials never sees another value.

- The fill of untouched land comes from the fraction of `ColumnSample.Surface`. Land of any other material is a full cell there.
- Only the top cell of land has a fill: nothing but air or fluid of the terrain lies on it. Land that is put on top makes the cell below full.
- Raycasts, collision boxes and bodies use the real height. A ray that passes above the land in a cell goes on.
- A block or an object in such a cell takes its place for reading. The land with its fill is there again when the block goes.
- `Fluid` in the cell stays as it is. How much of the cell it takes is up to the reader.

| Member of `VoxelWorld` | Does |
| --- | --- |
| `TryGetSurface` | Real height and material of the highest land of a column, without blocks, objects and fluids |
| `TryGetSurfaceRange` | Lowest and highest such height over a rectangle, for placing buildings and levelling |
| `SetSurface` | Earthwork: cuts the land down or raises it to a height. Layers below stay |
| `CopySpans` | The spans of a column without allocating |
| `TerrainFill` | The fill of the land in a cell, also below a block |
| `SetSpan` with a fill | Writes one cell |

After `SetSurface` the highest land has the asked height, also when the cut ends in a cave. When neither the land that is cut nor the material for raising is layered, the height is rounded down to a full cell. A column that ends up as it was generated loses its overlay, so it costs nothing to save.

### Smooth land

A layered material that also has `MaterialFlags.Smooth` joins its tops into slopes. The flag changes how the stored heights are read. It is not stored, so turning it on or off changes no save. `SmoothLand` is the one rule for the shape. The engine draws such land as slopes, and rays and bodies meet the same slopes. The rule works on whole numbers of 1/256 m. For a cell it reads one cell around it to the sides and two up and down, so a mesher that knows these gets the same as the world.

- Two columns side by side are joined if their smooth tops differ by less than 1 m. Around a corner the joined columns are one group, and all of them have the mean of their tops there. Between two groups is a cliff. A step of exactly 1 m is a cliff.
- So a hill that rises by less than 1 m from cell to cell is one surface, also where the diagonal rises by more. The rim of a pit is smooth along the pit.
- When the four columns at a corner are not joined all around, two of a group that are two steps apart must differ by less than 1 m as well. Otherwise the group is cut at the larger of the two steps, or at the lower one if both are equal. With this no corner is 1 m or more away from the top of its cell.
- Two triangles make the top of a cell. The edge between them joins the two opposite corners whose heights differ less.
- Blocks, stone, stepped land and air beside it do not count. The land runs up to them, or ends above them.
- A full cell under a block is flat. The roof of a tunnel does not join with the land in front of the tunnel, but its floor does.
- Smooth land that lies on something else should be at least two cells thick. A corner does not sink into the cell below when that is not smooth.
- The higher column draws the wall between two columns.

`VoxelWorld.ShapeAt` gives the shape of a cell. A mesher keeps a `SmoothCell` for each cell of its section and that border, takes blocks out of it with `SmoothLand.Copy` and calls `Shape` and `TryGetSide`. `CornerOf` gives what a normal at a corner needs.

Why two cells up and down are enough: count from the floor of a cell, so its top is at most at 1 m. A joined neighbour is at most a little below 2 m, and the next one a little below 3 m, in the second cell above. What goes on higher is 1 m or more above everything below 2 m, so it is not joined. Tests compare the rule with one that sees whole columns.

Rays and bodies use the same triangles:

- `Raycast` and `Pick` give the point on the slope and its normal in `SurfaceNormal`. `Normal` stays the side of the cell, up for a slope, and `Cell` is the cell that has the top, so digging and building work as before.
- A body stands with the middle of its feet on the triangles. This holds for `CharacterController` and `BodyMover`, also with a step height of 0, and at any speed. Slopes have no limit: the steepest one is a little less than 1 m per metre along an axis.
- Cliffs, blocks, objects and stepped land are walls or steps, as everywhere. Next to a cliff the wall has the height at the point nearest to the middle of the body.
- A body with no room to rise under a low ceiling stops there. One that is put into the land, or whose land is raised, comes out at the top when that is at most 8 m up.
- Rigid bodies do not turn, so they rest on the point under their middle. Friction holds them on a slope or lets them slide.
- `CollectBoxes` ends the box of a slope at its lowest corner. A body wider than 4 m, `VoxelSweep` and `SpatialQueries` meet only these boxes. `ICollisionSource.TryGround` gives the slope; a source that wraps another one passes on `HasSlopes` and `TryGround`.

Server and client must use the same flags. They compare them by themselves: `MaterialRegistry.ContentHash` covers ids, keys and flags, and a client that differs is refused with `ContentMismatch`.

## Solid objects

Buildings and rocks that are not made of cells are boxes in a `SolidSet` of `RedStrata.Physics`. `HostedWorld.Solids` is the set of a world, and `HostedWorld.Collision` includes it, so movers, characters and rigid bodies collide with it.

- `Add` takes 1 to 256 boxes and a number of the game, and returns an id. An object is at most 512 m long. Ids are never used twice, so an old one hits nothing.
- Objects do not move. To move one, remove it and add it again.
- Boxes lie along the axes. `SolidSet.Turn` turns the boxes of a model by quarter turns, in the direction of the yaw of cameras and meshes.
- `Overlap` finds the objects in a box, or answers whether a place is free. `TryRaycast` finds the first one along a ray. Neither looks at land.
- The set is not saved. The game fills and empties it with the regions ([09](09-game-api.md#rules)).

**Bodies where an object is added.** Look for them first with `PhysicsWorld.OverlapBodies`. Otherwise:

| Body | What happens |
| --- | --- |
| Character (`CharacterController`) | Walks out, and cannot come in again |
| `BodyMover` | Rises to the top when that is at most 8 m up, else holds still until the object goes |
| Rigid body | Is pushed out on the nearest side. That can be down into the ground, where it stays until the object goes |

**Sleeping rigid bodies.** A body that lies still sleeps. An edit of cells, a fluid level that changes, an object that is added or removed and a region that loads wake the bodies there, and the bodies that lean on these. So does a body that is destroyed, moved with `SetPosition` or kinematic and moving. A dynamic body that is pushed away wakes what lies on top of it. A body in a region that unloads sleeps on in its place. With a collision source of your own, call `PhysicsWorld.NotifyChanged`.

## Generation

A generator implements `IWorldGenerator`: a `GeneratorKey` (name and version) and `Build(GenerationGraph)`.

- **Column stages** shape a column. They run in the order of their `Requires` lists.
- **Material and fluid stages** decide what a cell holds. The first stage that answers wins.
- `FeatureGrid` places large features on a jittered grid.
- `ZoneMap` gives different areas to different generators.

Stages must be stateless, because workers run them. When the output changes, raise the version and keep the old generator for old worlds. For terrain with one height per column, `HeightGenerator` needs only two methods ([09](09-game-api.md#hellovoxel)).

## Determinism

World generation and everything a client recomputes must give the same bits on every platform.

- `RedStrata.Core.Determinism` only: `Hash64`, `DetMath`, `Noise`.
- `double`, never `float`. Allowed: `+ − × ÷`, `Math.Sqrt`, rounding, min and max, comparisons. No `Math.Sin`, `Exp`, `Pow`, `Log`, `Atan2` or fused multiply-add.
- No `System.Random`, clock, thread order or hash order.

## Fluids

`FluidSimulator` is a cellular simulation with levels and a limited spread per material (`FluidSettings`: ticks per step, maximum spread, infinite sources). It works only in active chunks and in a fixed order. Levels are saved with their region. When a region starts to simulate, the fluid at its border is looked at again.

A game can move its fluids in another way. `HostedWorldOptions.FluidRule` creates an `IFluidRule` instead of the simulator, which is the default rule itself. The host tells the rule which cells were edited, which regions came, started to simulate or left, and calls its `Tick`. The rule gets a `FluidContext`.

- **Bodies** float in `IFluidRule.Levels`, eighths of a cell. Call `FluidContext.LevelChanged` after each change there: it wakes bodies and marks the region for the save.
- **Meshes, light, rays and clients** see the fluid layer of the voxel world and not the levels. A rule that wants to appear there writes that layer. Otherwise the game draws its fluid itself.
- **Saving.** A rule whose state fits levels returns it from `CopyRegion`. Any other state, such as volumes, is saved as `IRegionData` by the same object. Call `FluidContext.RegionChanged` after a change that no level shows.
- **Entities.** When the rule gets `RegionLoaded`, the entities and the region data of the region are there, but not what the game makes from them, such as the solids of buildings. That comes with `HostedWorld.RegionLoaded`, before the next `Tick`. A rule for which buildings are in the way asks for the entities or is told by the game there.
- **Unload.** `IRegionData.Unload` comes first, then `IFluidRule.RegionUnloaded`, then `HostedWorld.RegionUnloaded`. The entities go before the last one. A damaged region has lost them earlier, so a rule reads neither cells nor entities in `RegionUnloaded`. A rule that is also region data hears of it twice.
- `HostedWorldOptions.FluidBudget`, also in `GameWorldOptions`, is the number of cells that a tick may work on, 256 by default.
- Outside of the regions between `RegionLoaded` and `RegionUnloaded` the land is generated, not what is stored. A rule keeps away from it.

The surface of a full cell is that of the same fluid above it, up to 32 cells higher, so a body in deep water rises to the top.

## Networks

`NetworkGraph` connects cells into networks for power, pipes or conveyors. Two neighbours are linked when both expose the shared side. The game decides what flows.

## Claims

`ClaimIndex` stores rectangular land claims that never overlap. The game decides who may do what.

## Regions

- `RegionResidency` decides which regions are in memory. A damaged region shows generated terrain, takes no edits and is never written.
- `RegionActivity` decides which loaded regions simulate. By default regions within 1 of a viewer or pin wake, at most 4 per tick, and regions further than 2 away freeze after 1200 ticks. On waking, the game learns how long a region was frozen.

[06](06-persistence.md) describes loading and unloading in a hosted world.
