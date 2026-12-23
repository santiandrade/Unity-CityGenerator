using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace CityGenerator.Editor
{
    /// <summary>
    /// SPEC 25: the optional street furniture (kerbs, crossings and plazas) and the decorations hung
    /// across the streets. Candidates are gathered over the whole city (or the entry's districts)
    /// before applying the density, so a rare piece really is rare instead of rounding to none in
    /// every block. Both keep clear of the sides of a corner Custom Place: its entrance is there.
    /// </summary>
    internal static class CityGeneratorStreetFurnitureBuilder
    {
        /// <param name="obstacles">Everything placed so far, plaza lawns included.</param>
        /// <param name="solidObstacles">The same without the lawns: what a piece standing on a plaza's grass has to avoid.</param>
        public static List<GameObject> BuildFurniture(
            IReadOnlyList<StreetFurnitureEntry> entries, IReadOnlyList<DistrictEntry> districts, Transform group,
            IReadOnlyList<BlockCell> blocks, IReadOnlyCollection<(int gridX, int gridY, int slot)> reservedSlots,
            System.Random random, List<GameObject> obstacles, List<GameObject> solidObstacles, ObstacleCache cache)
        {
            var placed = new List<GameObject>();
            // Sidewalk pieces first: the plaza ones need a second index (without the lawns), which
            // has to see them.
            Place(false, obstacles, cache);
            if (entries.All(entry => entry.placement != StreetFurniturePlacement.Plaza))
                return placed;

            var plazaCache = new ObstacleCache();
            var plazaObstacles = new List<GameObject>(solidObstacles);
            plazaObstacles.AddRange(placed);
            int before = placed.Count;
            Place(true, plazaObstacles, plazaCache);
            plazaCache.DestroyRemainingProbes();
            obstacles.AddRange(placed.GetRange(before, placed.Count - before));
            return placed;

            void Place(bool inPlazas, List<GameObject> avoid, ObstacleCache rects)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    StreetFurnitureEntry entry = entries[i];
                    if (entry.prefab == null || entry.density <= 0f || entry.placement == StreetFurniturePlacement.Plaza != inPlazas)
                        continue;

                    HashSet<(int, int)> cells = DistrictCells(entry.districts, districts);
                    var candidates = new List<PlacementCandidate>();
                    foreach (BlockCell block in blocks)
                    {
                        if (block.isPlaza != inPlazas && inPlazas || cells != null && !cells.Contains((block.gridX, block.gridY)))
                            continue;
                        candidates.AddRange(Candidates(entry.placement, block)
                            .Where(candidate => !IsReserved(block, candidate.position - block.center, reservedSlots)));
                    }

                    placed.AddRange(CityGeneratorPlacementEngine.PlaceByDensity(
                        candidates, new[] { entry.prefab }, entry.density, random, group, $"Furniture_{i}", avoid, rects));
                }
            }
        }

        private static List<PlacementCandidate> Candidates(StreetFurniturePlacement placement, BlockCell block) => placement switch
        {
            StreetFurniturePlacement.Plaza => CityGeneratorStreetCandidates.PlazaPathCandidates(block.center),
            StreetFurniturePlacement.Crossing => CityGeneratorStreetCandidates.KerbCandidates(block.center, CityGeneratorConstants.CrossingFurnitureOffsets, CityGeneratorConstants.KerbFurnitureInset),
            _ => CityGeneratorStreetCandidates.KerbCandidates(block.center, CityGeneratorConstants.KerbFurnitureOffsets, CityGeneratorConstants.KerbFurnitureInset),
        };

        /// <summary>
        /// Hangs each entry across the streets between two blocks. A span has no footprint but its
        /// colliders' (its posts), measured as one strip across the street: nothing else stands there
        /// but the kerb furniture it must avoid. Without colliders it avoids nothing and blocks nothing.
        /// </summary>
        public static List<GameObject> BuildSpans(
            IReadOnlyList<StreetSpanEntry> entries, IReadOnlyList<DistrictEntry> districts, Transform group,
            IReadOnlyList<BlockCell> blocks, IReadOnlyCollection<(int gridX, int gridY, int slot)> reservedSlots,
            System.Random random, List<GameObject> obstacles, ObstacleCache cache)
        {
            var placed = new List<GameObject>();
            if (entries.Count == 0)
                return placed;

            var blockByCell = blocks.ToDictionary(block => (block.gridX, block.gridY));
            var taken = new HashSet<Vector3>();
            for (int i = 0; i < entries.Count; i++)
            {
                StreetSpanEntry entry = entries[i];
                if (entry.prefab == null || entry.density <= 0f)
                    continue;

                HashSet<(int, int)> cells = DistrictCells(entry.districts, districts);
                var candidates = new List<PlacementCandidate>();
                foreach (BlockCell block in blocks)
                {
                    AddStreet(block, 1, 0, Vector3.forward, Quaternion.identity);
                    AddStreet(block, 0, 1, Vector3.right, Quaternion.Euler(0f, 90f, 0f));
                }

                void AddStreet(BlockCell block, int dx, int dy, Vector3 along, Quaternion rotation)
                {
                    if (!blockByCell.TryGetValue((block.gridX + dx, block.gridY + dy), out BlockCell next))
                        return;
                    if (cells != null && !cells.Contains((block.gridX, block.gridY)) && !cells.Contains((next.gridX, next.gridY)))
                        return;

                    Vector3 middle = (block.center + next.center) / 2f;
                    middle.y = CityGeneratorConstants.GroundDatumY;
                    foreach (float offset in CityGeneratorConstants.StreetSpanOffsets)
                    {
                        Vector3 position = middle + along * offset;
                        if (!IsReserved(block, position - block.center, reservedSlots) && !IsReserved(next, position - next.center, reservedSlots))
                            candidates.Add(new PlacementCandidate(position, rotation));
                    }
                }

                int target = Mathf.RoundToInt(entry.density * candidates.Count);
                CityGeneratorRandomUtility.Shuffle(candidates, random);
                bool standsOnPosts = TryGetColliderBounds(entry.prefab, out Bounds posts);
                int count = 0;
                foreach (PlacementCandidate candidate in candidates)
                {
                    if (count >= target)
                        break;
                    if (taken.Contains(candidate.position))
                        continue;

                    Rect rect = default;
                    if (standsOnPosts)
                    {
                        bool turned = candidate.rotation != Quaternion.identity;
                        Vector3 center = candidate.position + candidate.rotation * posts.center;
                        Vector2 size = turned ? new Vector2(posts.size.z, posts.size.x) : new Vector2(posts.size.x, posts.size.z);
                        rect = new Rect(center.x - size.x / 2f, center.z - size.y / 2f, size.x, size.y);
                        cache.SyncSpatialHash(obstacles);
                        if (cache.SpatialHashOverlaps(rect))
                            continue;
                    }

                    var instance = (GameObject)PrefabUtility.InstantiatePrefab(entry.prefab, group);
                    instance.name = $"Span_{i}_{count}";
                    instance.transform.SetPositionAndRotation(candidate.position, candidate.rotation);
                    if (standsOnPosts)
                    {
                        cache.SetRect(instance, rect);
                        obstacles.Add(instance);
                    }
                    taken.Add(candidate.position);
                    placed.Add(instance);
                    count++;
                }
            }

            return placed;
        }

        /// <summary>The cells of the named districts, or null (everywhere) when no name is given.</summary>
        private static HashSet<(int, int)> DistrictCells(List<string> names, IReadOnlyList<DistrictEntry> districts)
        {
            if (names == null || names.Count == 0)
                return null;

            var cells = new HashSet<(int, int)>();
            foreach (DistrictEntry district in districts)
            {
                if (district.cells != null && names.Any(name => SameName(name, district.name)))
                    cells.UnionWith(district.cells.Select(cell => (cell.x, cell.y)));
            }
            return cells;
        }

        internal static bool SameName(string a, string b)
            => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

        // Slot numbering of CityGeneratorBuildingBuilder.SlotOffsets: x first, then z.
        private static bool IsReserved(BlockCell block, Vector3 local, IReadOnlyCollection<(int gridX, int gridY, int slot)> reservedSlots)
        {
            int slot = (local.x > 0f ? 1 : 0) + (local.z > 0f ? 2 : 0);
            return reservedSlots.Contains((block.gridX, block.gridY, slot));
        }

        /// <summary>Bounds of a prefab's own colliders around its pivot; false when it has none.</summary>
        internal static bool TryGetColliderBounds(GameObject prefab, out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            Matrix4x4 toRoot = prefab.transform.worldToLocalMatrix;
            foreach (Collider collider in prefab.GetComponentsInChildren<Collider>(true))
            {
                Bounds local = collider switch
                {
                    BoxCollider box => new Bounds(box.center, box.size),
                    SphereCollider sphere => new Bounds(sphere.center, Vector3.one * (sphere.radius * 2f)),
                    CapsuleCollider capsule => CapsuleBounds(capsule),
                    MeshCollider { sharedMesh: not null } mesh => mesh.sharedMesh.bounds,
                    _ => new Bounds(Vector3.zero, Vector3.zero),
                };
                Matrix4x4 matrix = toRoot * collider.transform.localToWorldMatrix;
                for (int corner = 0; corner < 8; corner++)
                {
                    var sign = new Vector3((corner & 1) == 0 ? -1f : 1f, (corner & 2) == 0 ? -1f : 1f, (corner & 4) == 0 ? -1f : 1f);
                    Vector3 point = matrix.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents, sign));
                    if (any)
                        bounds.Encapsulate(point);
                    else
                        bounds = new Bounds(point, Vector3.zero);
                    any = true;
                }
            }
            return any;
        }

        private static Bounds CapsuleBounds(CapsuleCollider capsule)
        {
            Vector3 size = Vector3.one * (capsule.radius * 2f);
            size[capsule.direction] = Mathf.Max(capsule.height, capsule.radius * 2f);
            return new Bounds(capsule.center, size);
        }

        /// <summary>
        /// Height above the road of a span's lowest point over the carriageway, or
        /// <see cref="float.PositiveInfinity"/> when nothing of it is over the road. Reads the
        /// meshes' vertices (also of meshes not marked readable).
        /// </summary>
        internal static float ClearanceOverRoad(GameObject prefab)
        {
            float lowest = float.PositiveInfinity;
            float halfStreet = CityGeneratorConstants.StreetWidth / 2f;
            Matrix4x4 toRoot = prefab.transform.worldToLocalMatrix;
            foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                if (filter.sharedMesh == null)
                    continue;

                Matrix4x4 matrix = toRoot * filter.transform.localToWorldMatrix;
                using Mesh.MeshDataArray data = MeshUtility.AcquireReadOnlyMeshData(filter.sharedMesh);
                using var vertices = new NativeArray<Vector3>(data[0].vertexCount, Allocator.Temp);
                data[0].GetVertices(vertices);
                var points = new Vector3[vertices.Length];
                for (int i = 0; i < points.Length; i++)
                    points[i] = matrix.MultiplyPoint3x4(vertices[i]);

                // Edges are clipped at the kerbs, so a cable modelled as one long box between two
                // posts (no vertex over the road at all) is measured too.
                int[] triangles = filter.sharedMesh.isReadable ? filter.sharedMesh.triangles : ReadTriangles(data[0]);
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    for (int e = 0; e < 3; e++)
                        Measure(points[triangles[t + e]], points[triangles[t + (e + 1) % 3]]);
                }
            }
            return lowest + CityGeneratorConstants.GroundDatumY;

            void Measure(Vector3 a, Vector3 b)
            {
                if (a.x > b.x)
                    (a, b) = (b, a);
                if (b.x <= -halfStreet || a.x >= halfStreet)
                    return;

                float length = b.x - a.x;
                float from = length > 0f ? Mathf.Clamp01((-halfStreet - a.x) / length) : 0f;
                float to = length > 0f ? Mathf.Clamp01((halfStreet - a.x) / length) : 1f;
                lowest = Mathf.Min(lowest, Mathf.Lerp(a.y, b.y, from), Mathf.Lerp(a.y, b.y, to));
            }
        }

        private static int[] ReadTriangles(Mesh.MeshData data)
        {
            var all = new List<int>();
            for (int subMesh = 0; subMesh < data.subMeshCount; subMesh++)
            {
                using var indices = new NativeArray<int>(data.GetSubMesh(subMesh).indexCount, Allocator.Temp);
                data.GetIndices(indices, subMesh);
                all.AddRange(indices);
            }
            return all.ToArray();
        }
    }
}
