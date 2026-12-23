using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace CityGenerator.Editor
{
    /// <summary>
    /// Places street-level furniture (lamps, bins) and street vegetation on every
    /// block's sidewalk via the shared density placement engine. Callers thread the same
    /// obstacles list and <see cref="ObstacleCache"/> through each category so later categories
    /// avoid overlapping earlier ones.
    /// </summary>
    internal static class CityGeneratorStreetPropsBuilder
    {
        public static List<GameObject> BuildLamps(GameObject lampPrefab, float density, Transform group, IReadOnlyList<BlockCell> blocks, System.Random random, List<GameObject> obstacles, ObstacleCache cache, List<GameObject> variants = null, System.Random variantRandom = null)
        {
            return PlacePerBlock(lampPrefab, variants, variantRandom, density, group, blocks, random, obstacles, cache, "Lamp",
                block => CityGeneratorStreetCandidates.LampCandidates(block.center));
        }

        public static List<GameObject> BuildBins(GameObject binPrefab, float density, Transform group, IReadOnlyList<BlockCell> blocks, System.Random random, List<GameObject> obstacles, ObstacleCache cache, List<GameObject> variants = null, System.Random variantRandom = null)
        {
            return PlacePerBlock(binPrefab, variants, variantRandom, density, group, blocks, random, obstacles, cache, "Bin",
                block => CityGeneratorStreetCandidates.CornerCandidates(block.center));
        }

        public static List<GameObject> BuildStreetVegetation(VegetationSettings vegetationSettings, Transform group, IReadOnlyList<BlockCell> blocks, System.Random random, List<GameObject> obstacles, ObstacleCache cache)
        {
            if (vegetationSettings.prefabs.Count == 0 || vegetationSettings.density <= 0f)
                return new List<GameObject>();

            var placed = new List<GameObject>();
            int blockIndex = 0;

            foreach (BlockCell block in blocks)
            {
                List<PlacementCandidate> candidates = CityGeneratorStreetCandidates.EdgeCandidates(block.center, CityGeneratorConstants.StreetVegetationPointsPerSide);
                List<GameObject> blockPlaced = CityGeneratorPlacementEngine.PlaceByDensity(
                    candidates, vegetationSettings.prefabs, vegetationSettings.density, random, group, $"Tree_Street_{blockIndex}", obstacles, cache);
                placed.AddRange(blockPlaced);
                blockIndex++;
            }

            return placed;
        }

        /// <summary>SPEC 25: the main prefab plus its assigned (non-empty) variants.</summary>
        internal static List<GameObject> VariantPool(GameObject prefab, List<GameObject> variants)
        {
            var pool = new List<GameObject> { prefab };
            if (variants != null)
                pool.AddRange(variants.Where(variant => variant != null));
            return pool;
        }

        /// <summary>Consumes no random number when there is nothing to choose from.</summary>
        internal static GameObject PickVariant(List<GameObject> pool, System.Random random)
        {
            return pool.Count > 1 && random != null ? pool[random.Next(pool.Count)] : pool[0];
        }

        private static List<GameObject> PlacePerBlock(
            GameObject prefab, List<GameObject> variants, System.Random variantRandom, float density, Transform group, IReadOnlyList<BlockCell> blocks, System.Random random,
            List<GameObject> obstacles, ObstacleCache cache, string namePrefix, Func<BlockCell, List<PlacementCandidate>> candidateGenerator)
        {
            if (prefab == null || density <= 0f)
                return new List<GameObject>();

            var prefabPool = new List<GameObject> { prefab };
            List<GameObject> choices = VariantPool(prefab, variants);
            var placed = new List<GameObject>();
            int blockIndex = 0;

            foreach (BlockCell block in blocks)
            {
                prefabPool[0] = PickVariant(choices, variantRandom);
                List<PlacementCandidate> candidates = candidateGenerator(block);
                List<GameObject> blockPlaced = CityGeneratorPlacementEngine.PlaceByDensity(
                    candidates, prefabPool, density, random, group, $"{namePrefix}_{blockIndex}", obstacles, cache);
                placed.AddRange(blockPlaced);
                blockIndex++;
            }

            return placed;
        }
    }
}
