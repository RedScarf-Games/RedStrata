# Voxel vertex format v2 (8 bytes)

Produced by `SectionMesher`, consumed by `RedStrata.Render.GL` (and any future renderer).

| Offset | Type | Meaning |
|---|---|---|
| 0, 1, 2 | u8 x, y, z | 0..16, position within the 16x16x16 section |
| 3 | u8 flags | bits 0-2 normal (0 +X, 1 -X, 2 +Y, 3 -Y, 4 +Z, 5 -Z, 6 cross plane x=z, 7 cross plane x=16-z); bits 3-4 AO 0 (darkest)..3 (open); bit 5 alpha cutout; bit 6 turned, see below; bit 7 emissive |
| 4, 5 | u16 LE | texture-array layer (+Y TopLayer, -Y BottomLayer, sides and cross planes SideLayer) |
| 6 | u8 light | low nibble sky 0..15, high nibble block 0..15 |
| 7 | u8 tint | tint palette index 0..15 (0 = white) |

Section `(cx, sy, cz)` has world origin `(cx*16, sy*16, cz*16)`; Y is up. Vertices come in quads of 4,
counter-clockwise seen from the normal side; draw as triangles `(0,1,2)`, `(0,2,3)`. The mesher rotates the corner
order when `ao0 + ao2 < ao1 + ao3` (light rotates with it). UVs derive from position and normal in the shader.

The first vertex of a quad is its corner 0, or corner 1 with the bit "turned", which all four vertices have. With the index of the vertex
modulo 4 the shader finds the corner, and moves it outward by a part of a pixel. The first vertex of each list must therefore be at the
start of its buffer. Along the two axes after the one of the normal, in the order x, y, z, x, corners 0 to 3 are low/low, high/low,
high/high and low/high for +X, +Y and +Z, and low/low, low/high, high/high and high/low for the others.

Corner light is the average (sky and block separately, rounded) over the up to 4 non-opaque cells in front of the face
around that corner; without an `IVoxelLightQuery` it is sky 15, block 0. Greedy merge happens only for cells whose four
corners have equal AO and equal light, and requires equal appearance, AO and light across the merged cells.

Faces are emitted toward any neighbour that is not full (Opaque, or Surface without a fill); Translucent faces are hidden by an identical neighbour. Cross
cells emit 4 quads (two planes, both windings) into the opaque list with the cutout bit, AO 3 and the light of the cell.
Opaque, Cutout and Cross go to the opaque list; Translucent to the translucent list (draw after, blended, no depth write).

Cells with the mode Surface give nothing here. They are in the surface list below.

# Surface vertex format v1 (16 bytes)

`SurfaceVertex`, produced by an `ISurfaceMesher` (built in: `SteppedMesher`) into `MeshBuffer.Surface`. Opaque.

| Offset | Type | Meaning |
|---|---|---|
| 0, 2, 4 | i16 LE x, y, z | 1/256 m from the lowest corner of the section, -1..4097 with the overlap below; y of smooth land -258..4352 |
| 6 | u16 LE | texture-array layer; 65535 is the placeholder |
| 8, 9, 10 | i8 x, y, z | normal, length 127 |
| 11 | u8 flags | bits 0-3 occlusion 0 (darkest)..15 (open); bit 7 emissive |
| 12 | u8 light | low nibble sky 0..15, high nibble block 0..15 |
| 13 | u8 tint | tint palette index 0..15 (0 = white) |
| 14 | u8 | second layer, for blending |
| 15 | u8 | share of the second layer, 0..255 |

Quads, winding and triangles are those of the cube format. `SteppedMesher` draws tops at the height of the land, sides from
there down to the height of the neighbour, and bottoms where the cell below is not full. A full cell looks as it would in
the cube list: same faces, corner light and occlusion (0, 5, 10, 15 for AO 0..3). It does not blend layers.

Land of a `Smooth` material has the corners that `SmoothLand.Shape` gives. Each cell has one quad for its top, cut along the diagonal that
the rule names, and one for each wall. The normal of a corner that joins is that of the land around it, the same in all four
cells; at a cliff it is that of the cell. Light and occlusion of a joined corner are the same in all four cells too.

Every quad of a step is 1/256 m larger on all four sides than the face it covers. Where a corner of one quad lies on the edge of
another, or two sections meet, rounding leaves single pixels free otherwise. The cube format has whole metres only, so its
shader makes the overlap. Slopes that join share their corners exactly and are not larger. Every other edge of such a top has a strip 1/256 m
wide that goes on outward: level over a wall of the same cell, else 3/256 m down, under the land beside it.
