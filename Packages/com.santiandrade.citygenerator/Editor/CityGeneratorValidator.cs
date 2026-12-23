using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace CityGenerator.Editor
{
    /// <summary>One problem found by <see cref="CityGeneratorValidator.ValidateDetailed"/>, tied to the settings path that caused it.</summary>
    internal readonly struct CityGeneratorValidationIssue
    {
        /// <summary>Relative path within <see cref="CityGeneratorSettings"/> (e.g. "ground.roadBasePrefab"), matching the paths <c>CityGeneratorWindow.FindProperty</c> resolves. Used by the window to highlight the offending field/card.</summary>
        public readonly string settingsPath;
        public readonly string message;
        /// <summary>Non-blocking issues still highlight their card/tab and appear in the validation panel, but never disable the Build buttons.</summary>
        public readonly bool isWarning;

        public CityGeneratorValidationIssue(string settingsPath, string message, bool isWarning = false)
        {
            this.settingsPath = settingsPath;
            this.message = message;
            this.isWarning = isWarning;
        }
    }

    /// <summary>
    /// Validates a <see cref="CityGeneratorSettings"/> instance before generation starts.
    /// </summary>
    internal static class CityGeneratorValidator
    {
        private const float PercentageTolerance = 0.01f;

        /// <summary>
        /// Same checks as <see cref="Validate"/>, but each issue carries the settings path that
        /// caused it, so a caller (the window) can highlight the offending field live instead of
        /// only showing text after Build is pressed.
        /// </summary>
        /// <param name="pedestrianPreview">
        /// SPEC 12: an already-built <see cref="CityGeneratorPedestrianPreview"/> for the current
        /// settings, reused to resolve Custom Pedestrians' node connectivity instead of building a
        /// second one -- pass the window's own cached preview (<c>CityGeneratorCustomPedestrianList.CurrentPreview</c>)
        /// when available. If null and at least one Custom Pedestrian entry needs checking, a
        /// throwaway preview is built and disposed here instead.
        /// </param>
        public static bool ValidateDetailed(CityGeneratorSettings settings, out List<CityGeneratorValidationIssue> issues, CityGeneratorPedestrianPreview pedestrianPreview = null)
        {
            issues = new List<CityGeneratorValidationIssue>();

            if (settings.ground.roadBasePrefab == null)
                issues.Add(new CityGeneratorValidationIssue("ground.roadBasePrefab", "Ground: Road Base prefab is required."));
            if (settings.ground.sidewalkPrefab == null)
                issues.Add(new CityGeneratorValidationIssue("ground.sidewalkPrefab", "Ground: Sidewalk prefab is required."));
            if (settings.ground.roadLinePrefab == null)
                issues.Add(new CityGeneratorValidationIssue("ground.roadLinePrefab", "Ground: Road Line prefab is required."));
            if (settings.ground.crosswalkLinePrefab == null)
                issues.Add(new CityGeneratorValidationIssue("ground.crosswalkLinePrefab", "Ground: Crosswalk Line prefab is required."));

            // The sliders only clamp what they display: a size saved by an earlier version with a
            // larger MaxGridSize (or set from code) would otherwise still be generated as-is, and
            // a custom cell outside the canvas would be placed off the networks' fixed axes.
            int minGrid = CityGeneratorConstants.MinGridSize;
            int maxGrid = CityGeneratorConstants.MaxGridSize;
            if (settings.general.useCustomGrid)
            {
                foreach (Vector2Int cell in settings.general.customBlockCells)
                {
                    if (cell.x < 0 || cell.y < 0 || cell.x >= maxGrid || cell.y >= maxGrid)
                    {
                        issues.Add(new CityGeneratorValidationIssue("general.customBlockCells", $"Grid: the custom shape has blocks outside the {maxGrid}x{maxGrid} canvas. Re-enter Customize mode to draw it again."));
                        break;
                    }
                }
            }
            else
            {
                if (settings.general.gridWidth < minGrid || settings.general.gridWidth > maxGrid)
                    issues.Add(new CityGeneratorValidationIssue("general.gridWidth", $"Grid: Grid Width must be between {minGrid} and {maxGrid}."));
                if (settings.general.gridHeight < minGrid || settings.general.gridHeight > maxGrid)
                    issues.Add(new CityGeneratorValidationIssue("general.gridHeight", $"Grid: Grid Height must be between {minGrid} and {maxGrid}."));
            }

            if (settings.general.useCustomGrid && settings.ground.emptyBlockPrefab == null)
                issues.Add(new CityGeneratorValidationIssue("ground.emptyBlockPrefab", "Ground: Empty Block prefab is required while Customize mode is on (it fills the gaps of the custom shape)."));

            if (settings.general.plazaCells.Count > 0 && settings.plaza.lawnPrefab == null)
                issues.Add(new CityGeneratorValidationIssue("plaza.lawnPrefab", "Plaza: Lawn prefab is required when at least one plaza cell is selected."));

            if (settings.general.playerEnabled && settings.general.playerPrefab == null)
                issues.Add(new CityGeneratorValidationIssue("general.playerPrefab", "Player: Player Prefab is required when Player is enabled."));

            if (settings.general.playerEnabled && settings.general.inputActions == null)
                issues.Add(new CityGeneratorValidationIssue("general.inputActions", "Player: Input Actions asset is required when Player is enabled (otherwise the generated camera silently gets no input)."));

            for (int i = 0; i < settings.buildingPrefabs.Count; i++)
            {
                GameObject buildingPrefab = settings.buildingPrefabs[i];
                if (buildingPrefab == null)
                    issues.Add(new CityGeneratorValidationIssue("buildingPrefabs", $"Buildings: entry {i + 1} is empty and will be skipped.", isWarning: true));
                else if (buildingPrefab.GetComponentInChildren<Renderer>() == null)
                    issues.Add(new CityGeneratorValidationIssue("buildingPrefabs", $"Buildings: entry {i + 1} ('{buildingPrefab.name}') has no Renderer in its hierarchy, so its footprint falls back to a fake 0.5m size.", isWarning: true));
            }

            GameObject trafficLightPrefab = settings.props.TrafficLightPrefab;
            string trafficLightPath = settings.props.TrafficLightPrefabPath;
            string trafficLightLabel = settings.props.trafficLightSide == TrafficLightSide.Left ? "Left Traffic Light" : "Right Traffic Light";
            if (trafficLightPrefab != null && trafficLightPrefab.GetComponentInChildren<Renderer>() == null)
                issues.Add(new CityGeneratorValidationIssue(trafficLightPath, $"Props: {trafficLightLabel} prefab has no Renderer in its hierarchy, so its footprint falls back to a fake 0.5m size.", isWarning: true));
            if (settings.props.lampPrefab != null && settings.props.lampPrefab.GetComponentInChildren<Renderer>() == null)
                issues.Add(new CityGeneratorValidationIssue("props.lampPrefab", "Props: Lamp prefab has no Renderer in its hierarchy, so its footprint falls back to a fake 0.5m size.", isWarning: true));
            if (settings.props.binPrefab != null && settings.props.binPrefab.GetComponentInChildren<Renderer>() == null)
                issues.Add(new CityGeneratorValidationIssue("props.binPrefab", "Props: Bin prefab has no Renderer in its hierarchy, so its footprint falls back to a fake 0.5m size.", isWarning: true));
            for (int i = 0; i < settings.vegetation.prefabs.Count; i++)
            {
                if (settings.vegetation.prefabs[i] == null)
                    issues.Add(new CityGeneratorValidationIssue("vegetation.prefabs", $"Vegetation: entry {i + 1} is empty and will be skipped.", isWarning: true));
            }

            ValidateDecoration(settings, issues);

            if (settings.general.inputActions != null)
                ValidateInputActions(settings, issues);

            // Asked straight to the builder's own predicate rather than re-derived here: the two
            // once disagreed and let a 1x2 (or Custom, T-intersection) city pass validation with
            // no prefab, only to instantiate a null one during generation. Note the lights are
            // built even with Include Traffic off (see CityGeneratorContentAssembler), so this
            // requirement is deliberately independent of it.
            bool hasSignalledIntersection = settings.general.useCustomGrid
                ? CityGeneratorTrafficBuilder.HasSignalledIntersection(settings.general.customBlockCells)
                : CityGeneratorTrafficBuilder.HasSignalledIntersection(settings.general.gridWidth, settings.general.gridHeight);
            if (hasSignalledIntersection)
            {
                if (trafficLightPrefab == null)
                {
                    issues.Add(new CityGeneratorValidationIssue(trafficLightPath, $"Props: {trafficLightLabel} prefab is required when the grid has at least one signalled intersection (a 4-way, or a T-intersection along the grid's border)."));
                }
                else if (trafficLightPrefab.GetComponent<Runtime.TrafficLight>() == null)
                {
                    issues.Add(new CityGeneratorValidationIssue(trafficLightPath, $"Props: {trafficLightLabel} prefab must have a TrafficLight component."));
                }
            }

            if (settings.vegetation.density > 0f && settings.vegetation.prefabs.Count == 0)
                issues.Add(new CityGeneratorValidationIssue("vegetation.prefabs", "Vegetation: at least one prefab is required when Density > 0."));

            if (settings.general.includeTraffic && settings.general.vehicleCount > 0)
            {
                if (settings.vehicles.Count == 0)
                {
                    issues.Add(new CityGeneratorValidationIssue("vehicles", "Vehicles: at least one vehicle entry is required when Vehicle Count > 0."));
                }
                else
                {
                    float percentageSum = 0f;
                    for (int i = 0; i < settings.vehicles.Count; i++)
                    {
                        VehicleEntry entry = settings.vehicles[i];
                        if (entry.prefab == null)
                            issues.Add(new CityGeneratorValidationIssue("vehicles", $"Vehicles: entry {i + 1} is missing its prefab."));
                        else if (entry.prefab.GetComponentInChildren<Renderer>() == null)
                            issues.Add(new CityGeneratorValidationIssue("vehicles", $"Vehicles: entry {i + 1} ('{entry.prefab.name}') has no Renderer in its hierarchy, so its footprint falls back to a fake 0.5m size.", isWarning: true));
                        percentageSum += entry.percentage;
                    }

                    if (Mathf.Abs(percentageSum - 100f) > PercentageTolerance)
                        issues.Add(new CityGeneratorValidationIssue("vehicles", $"Vehicles: percentages must sum to 100 (currently {percentageSum:0.##})."));
                }
            }

            if (settings.general.includePedestrians && settings.general.pedestrianCount > 0)
            {
                if (settings.pedestrians.Count == 0)
                {
                    issues.Add(new CityGeneratorValidationIssue("pedestrians", "Pedestrians: at least one pedestrian entry is required when Pedestrian Count > 0."));
                }
                else
                {
                    float percentageSum = 0f;
                    for (int i = 0; i < settings.pedestrians.Count; i++)
                    {
                        PedestrianEntry entry = settings.pedestrians[i];
                        if (entry.prefab == null)
                            issues.Add(new CityGeneratorValidationIssue("pedestrians", $"Pedestrians: entry {i + 1} is missing its prefab."));
                        else if (entry.prefab.GetComponentInChildren<Renderer>() == null)
                            issues.Add(new CityGeneratorValidationIssue("pedestrians", $"Pedestrians: entry {i + 1} ('{entry.prefab.name}') has no Renderer in its hierarchy, so its footprint falls back to a fake 0.5m size.", isWarning: true));
                        percentageSum += entry.percentage;
                    }

                    if (Mathf.Abs(percentageSum - 100f) > PercentageTolerance)
                        issues.Add(new CityGeneratorValidationIssue("pedestrians", $"Pedestrians: percentages must sum to 100 (currently {percentageSum:0.##})."));
                }
            }

            if (settings.player.walkSpeed > settings.player.runSpeed)
                issues.Add(new CityGeneratorValidationIssue("player.runSpeed", "Player: Run Speed must be greater than or equal to Walk Speed."));
            if (settings.player.walkSpeed <= 0f || settings.player.runSpeed <= 0f)
                issues.Add(new CityGeneratorValidationIssue("player.walkSpeed", "Player: Walk Speed and Run Speed must both be greater than zero (a zero speed divides by zero in the animation blend tree)."));
            else if (Mathf.Approximately(settings.player.walkSpeed, settings.player.runSpeed))
                issues.Add(new CityGeneratorValidationIssue("player.walkSpeed", "Player: Walk Speed and Run Speed must be different (equal values collapse the animation blend tree's walk/run range)."));

            if (settings.pedestrianBehaviour.walkReferenceSpeed <= 0f || settings.pedestrianBehaviour.runReferenceSpeed <= 0f)
                issues.Add(new CityGeneratorValidationIssue("pedestrianBehaviour.walkReferenceSpeed", "Pedestrians: Walk Reference Speed and Run Reference Speed must both be greater than zero (a zero speed divides by zero in the animation blend tree)."));
            else if (Mathf.Approximately(settings.pedestrianBehaviour.walkReferenceSpeed, settings.pedestrianBehaviour.runReferenceSpeed))
                issues.Add(new CityGeneratorValidationIssue("pedestrianBehaviour.walkReferenceSpeed", "Pedestrians: Walk Reference Speed and Run Reference Speed must be different (equal values collapse the animation blend tree's walk/run range)."));

            if (settings.player.controllerHeight <= 0f)
                issues.Add(new CityGeneratorValidationIssue("player.controllerHeight", "Player: Controller Height must be greater than zero."));
            if (settings.player.controllerRadius <= 0f)
                issues.Add(new CityGeneratorValidationIssue("player.controllerRadius", "Player: Controller Radius must be greater than zero."));
            if (settings.player.controllerStepOffset < 0f)
                issues.Add(new CityGeneratorValidationIssue("player.controllerStepOffset", "Player: Controller Step Offset must not be negative."));
            if (settings.player.controllerSkinWidth < 0f)
                issues.Add(new CityGeneratorValidationIssue("player.controllerSkinWidth", "Player: Controller Skin Width must not be negative."));
            if (settings.player.controllerStepOffset >= settings.player.controllerHeight)
                issues.Add(new CityGeneratorValidationIssue("player.controllerStepOffset", "Player: Controller Step Offset must be smaller than Controller Height."));
            if (settings.player.controllerSkinWidth >= settings.player.controllerRadius)
                issues.Add(new CityGeneratorValidationIssue("player.controllerSkinWidth", "Player: Controller Skin Width must be smaller than Controller Radius."));

            if (settings.camera.minPitch >= settings.camera.maxPitch)
                issues.Add(new CityGeneratorValidationIssue("camera.maxPitch", "Camera: Max Pitch must be greater than Min Pitch."));
            if (settings.camera.minDistance > settings.camera.distance)
                issues.Add(new CityGeneratorValidationIssue("camera.distance", "Camera: Distance must be greater than or equal to Min Distance."));

            if (settings.pedestrianBehaviour.idleStopDurationMin > settings.pedestrianBehaviour.idleStopDurationMax)
                issues.Add(new CityGeneratorValidationIssue("pedestrianBehaviour.idleStopDurationMax", "Pedestrians: Idle Stop Duration Max must be greater than or equal to Idle Stop Duration Min."));

            if (settings.pedestrianBehaviour.arriveRadius < 0f)
                issues.Add(new CityGeneratorValidationIssue("pedestrianBehaviour.arriveRadius", "Pedestrians: Arrive Radius must not be negative."));
            if (settings.pedestrianBehaviour.idleStopDurationMin < 0f)
                issues.Add(new CityGeneratorValidationIssue("pedestrianBehaviour.idleStopDurationMin", "Pedestrians: Idle Stop Duration Min must not be negative."));
            if (settings.pedestrianBehaviour.idleStopDurationMax < 0f)
                issues.Add(new CityGeneratorValidationIssue("pedestrianBehaviour.idleStopDurationMax", "Pedestrians: Idle Stop Duration Max must not be negative."));

            if (settings.crowd.separationCellSize < 0f)
                issues.Add(new CityGeneratorValidationIssue("crowd.separationCellSize", "Crowd: Separation Cell Size must not be negative."));
            if (settings.crowd.separationRadius < 0f)
                issues.Add(new CityGeneratorValidationIssue("crowd.separationRadius", "Crowd: Separation Radius must not be negative."));
            if (settings.crowd.playerAvoidanceRadius < 0f)
                issues.Add(new CityGeneratorValidationIssue("crowd.playerAvoidanceRadius", "Crowd: Player Avoidance Radius must not be negative."));
            if (settings.crowd.staggerDistance < 0f)
                issues.Add(new CityGeneratorValidationIssue("crowd.staggerDistance", "Crowd: Stagger Distance must not be negative."));

            ValidateDistricts(settings, issues);
            ValidateCustomPlaces(settings, issues);
            ValidateCustomPedestrians(settings, issues, pedestrianPreview);
            ValidateMinimap(settings, issues);
            ValidateAudio(settings, issues);

            return !issues.Exists(issue => !issue.isWarning);
        }

        /// <summary>Blocking: an enabled Ambience/Plazas card with no entries, or an entry missing its clip, would silently play nothing — same "required field" treatment as every other prefab list in the tool.</summary>
        private static void ValidateAudio(CityGeneratorSettings settings, List<CityGeneratorValidationIssue> issues)
        {
            if (settings.audio.ambience.enabled)
            {
                if (settings.audio.ambience.clips.Count == 0)
                    issues.Add(new CityGeneratorValidationIssue("audio.ambience.clips", "Audio: Ambience is enabled but has no clip entries."));
                for (int i = 0; i < settings.audio.ambience.clips.Count; i++)
                {
                    if (settings.audio.ambience.clips[i].clip == null)
                        issues.Add(new CityGeneratorValidationIssue("audio.ambience.clips", $"Audio: Ambience entry {i + 1} is missing its clip."));
                }
            }

            if (settings.audio.plazaAudio.enabled)
            {
                if (settings.audio.plazaAudio.clips.Count == 0)
                    issues.Add(new CityGeneratorValidationIssue("audio.plazaAudio.clips", "Audio: Plazas is enabled but has no clip entries."));
                for (int i = 0; i < settings.audio.plazaAudio.clips.Count; i++)
                {
                    if (settings.audio.plazaAudio.clips[i].clip == null)
                        issues.Add(new CityGeneratorValidationIssue("audio.plazaAudio.clips", $"Audio: Plazas entry {i + 1} is missing its clip."));
                }
            }
        }

        // Both non-blocking: neither condition breaks generation, they just warn about a
        // consequence the user might not expect (memory/disk cost, or a zoom level that could
        // never show anything beyond the snapshot's own edge).
        private const int MinimapTextureResolutionWarningThreshold = 4096;

        private static void ValidateMinimap(CityGeneratorSettings settings, List<CityGeneratorValidationIssue> issues)
        {
            if (!settings.minimap.enabled)
                return;

            if (settings.minimap.textureResolution > MinimapTextureResolutionWarningThreshold)
                issues.Add(new CityGeneratorValidationIssue("minimap.textureResolution",
                    $"Minimap: Texture Resolution {settings.minimap.textureResolution}px is above {MinimapTextureResolutionWarningThreshold}px — a large snapshot costs noticeable texture memory and disk space for the generated PNG asset.",
                    isWarning: true));

            float width;
            float depth;
            if (settings.general.useCustomGrid && settings.general.customBlockCells.Count > 0)
            {
                int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
                foreach (Vector2Int cell in settings.general.customBlockCells)
                {
                    minX = Mathf.Min(minX, cell.x); maxX = Mathf.Max(maxX, cell.x);
                    minY = Mathf.Min(minY, cell.y); maxY = Mathf.Max(maxY, cell.y);
                }
                width = (maxX - minX + 1) * CityGeneratorConstants.CellPitch + 2f * CityGeneratorConstants.RoadBaseMargin;
                depth = (maxY - minY + 1) * CityGeneratorConstants.CellPitch + 2f * CityGeneratorConstants.RoadBaseMargin;
            }
            else
            {
                width = settings.general.gridWidth * CityGeneratorConstants.CellPitch + 2f * CityGeneratorConstants.RoadBaseMargin;
                depth = settings.general.gridHeight * CityGeneratorConstants.CellPitch + 2f * CityGeneratorConstants.RoadBaseMargin;
            }
            float coveredHalfExtent = Mathf.Min(width, depth) / 2f;
            if (settings.minimap.viewRadiusMeters > coveredHalfExtent)
                issues.Add(new CityGeneratorValidationIssue("minimap.viewRadiusMeters",
                    $"Minimap: View Radius ({settings.minimap.viewRadiusMeters:0.#}m) is larger than the snapshot's covered world size (~{coveredHalfExtent:0.#}m half-extent) — the HUD could never zoom out far enough to show it.",
                    isWarning: true));
        }

        /// <summary>
        /// SPEC 21. Blocking: a missing or duplicate name (trimmed, case-insensitive), no blocks,
        /// a block outside the grid / no longer in the Custom Grid shape, a plaza block, a block
        /// claimed by two districts, or no usable building prefab. A stray null entry or a prefab
        /// with no Renderer only warns, worded like the base Buildings list. A block that stops
        /// existing when the grid changes is reported rather than pruned, so the user never loses
        /// or keeps data without knowing.
        /// </summary>
        private static void ValidateDistricts(CityGeneratorSettings settings, List<CityGeneratorValidationIssue> issues)
        {
            List<DistrictEntry> districts = settings.districts;
            if (districts == null || districts.Count == 0)
                return;

            var plazaLookup = new HashSet<Vector2Int>(settings.general.plazaCells);
            var customBlockLookup = settings.general.useCustomGrid ? new HashSet<Vector2Int>(settings.general.customBlockCells) : null;
            // Blocks are named with the same (row, column) numbers the grid previews show.
            int displayRowCount = CityGeneratorGrid.DisplayRowCount(settings.general.useCustomGrid, settings.general.gridHeight);
            var ownerByCell = new Dictionary<Vector2Int, int>();

            for (int i = 0; i < districts.Count; i++)
            {
                DistrictEntry entry = districts[i];
                bool hasName = !string.IsNullOrWhiteSpace(entry.name);
                string label = hasName ? $"'{entry.name.Trim()}'" : $"entry {i + 1}";

                if (!hasName)
                    issues.Add(new CityGeneratorValidationIssue("districts", $"Districts: entry {i + 1} needs a name."));

                if (entry.cells == null || entry.cells.Count == 0)
                {
                    issues.Add(new CityGeneratorValidationIssue("districts", $"Districts: {label} has no blocks — click at least one block in its grid preview."));
                }
                else
                {
                    var seenInEntry = new HashSet<Vector2Int>();
                    foreach (Vector2Int cell in entry.cells)
                    {
                        if (!seenInEntry.Add(cell))
                            continue;

                        if (settings.general.useCustomGrid)
                        {
                            if (!customBlockLookup.Contains(cell))
                            {
                                issues.Add(new CityGeneratorValidationIssue("districts", $"Districts: {label} includes block {CityGeneratorGrid.FormatCell(cell, displayRowCount)}, which no longer exists in the custom grid shape."));
                                continue;
                            }
                        }
                        else if (cell.x < 0 || cell.x >= settings.general.gridWidth || cell.y < 0 || cell.y >= settings.general.gridHeight)
                        {
                            issues.Add(new CityGeneratorValidationIssue("districts", $"Districts: {label} includes {CityGeneratorGrid.FormatCellOutsideGrid(cell, displayRowCount)}, outside the grid ({settings.general.gridHeight} rows x {settings.general.gridWidth} columns)."));
                            continue;
                        }

                        if (plazaLookup.Contains(cell))
                            issues.Add(new CityGeneratorValidationIssue("districts", $"Districts: {label} includes block {CityGeneratorGrid.FormatCell(cell, displayRowCount)}, which is a plaza block."));

                        if (ownerByCell.TryGetValue(cell, out int owner))
                        {
                            DistrictEntry other = districts[owner];
                            string otherLabel = string.IsNullOrWhiteSpace(other.name) ? $"entry {owner + 1}" : $"'{other.name.Trim()}'";
                            issues.Add(new CityGeneratorValidationIssue("districts", $"Districts: block {CityGeneratorGrid.FormatCell(cell, displayRowCount)} belongs to both {otherLabel} and {label} — a block can belong to one district at most."));
                        }
                        else
                        {
                            ownerByCell[cell] = i;
                        }
                    }
                }

                bool hasUsablePrefab = false;
                if (entry.buildingPrefabs != null)
                {
                    for (int p = 0; p < entry.buildingPrefabs.Count; p++)
                    {
                        GameObject prefab = entry.buildingPrefabs[p];
                        if (prefab == null)
                        {
                            issues.Add(new CityGeneratorValidationIssue("districts", $"Districts: {label} building entry {p + 1} is empty and will be skipped.", isWarning: true));
                            continue;
                        }

                        hasUsablePrefab = true;
                        if (prefab.GetComponentInChildren<Renderer>() == null)
                            issues.Add(new CityGeneratorValidationIssue("districts", $"Districts: {label} building entry {p + 1} ('{prefab.name}') has no Renderer in its hierarchy, so its footprint falls back to a fake 0.5m size.", isWarning: true));
                    }
                }

                if (!hasUsablePrefab)
                    issues.Add(new CityGeneratorValidationIssue("districts", $"Districts: {label} needs at least one building prefab."));
            }

            for (int i = 0; i < districts.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(districts[i].name))
                    continue;

                for (int j = i + 1; j < districts.Count; j++)
                {
                    if (string.IsNullOrWhiteSpace(districts[j].name)
                        || !string.Equals(districts[i].name.Trim(), districts[j].name.Trim(), System.StringComparison.OrdinalIgnoreCase))
                        continue;

                    issues.Add(new CityGeneratorValidationIssue("districts", $"Districts: entries {i + 1} and {j + 1} both use the name '{districts[i].name.Trim()}' — names must be unique."));
                }
            }
        }

        /// <summary>
        /// Per-entry blocking checks for Custom Places: title, prefab, an assigned position that
        /// resolves to a real, non-plaza block, no two entries claiming the same slot (a
        /// whole-block entry conflicts with any entry in the same block; two corner entries
        /// conflict only when they share the same corner), and no two entries sharing the same
        /// title.
        /// </summary>
        private static void ValidateCustomPlaces(CityGeneratorSettings settings, List<CityGeneratorValidationIssue> issues)
        {
            List<CustomPlaceEntry> customPlaces = settings.customPlaces;
            var plazaLookup = new HashSet<Vector2Int>(settings.general.plazaCells);
            var customBlockLookup = settings.general.useCustomGrid ? new HashSet<Vector2Int>(settings.general.customBlockCells) : null;
            // Blocks are named with the same (row, column) numbers the grid previews show.
            int displayRowCount = CityGeneratorGrid.DisplayRowCount(settings.general.useCustomGrid, settings.general.gridHeight);

            for (int i = 0; i < customPlaces.Count; i++)
            {
                CustomPlaceEntry entry = customPlaces[i];
                string label = string.IsNullOrEmpty(entry.title) ? $"entry {i + 1}" : $"'{entry.title}'";

                if (string.IsNullOrEmpty(entry.title))
                    issues.Add(new CityGeneratorValidationIssue("customPlaces", $"Custom Places: entry {i + 1} needs a title."));

                if (entry.prefab == null)
                    issues.Add(new CityGeneratorValidationIssue("customPlaces", $"Custom Places: {label} is missing its prefab."));

                if (!entry.positionAssigned)
                {
                    issues.Add(new CityGeneratorValidationIssue("customPlaces", $"Custom Places: {label} has no position assigned yet — click a block (and a quadrant, if not occupying the full block) in its grid preview."));
                    continue;
                }

                if (settings.general.useCustomGrid)
                {
                    if (!customBlockLookup.Contains(entry.blockCell))
                        issues.Add(new CityGeneratorValidationIssue("customPlaces", $"Custom Places: {label} points at block {CityGeneratorGrid.FormatCell(entry.blockCell, displayRowCount)}, which no longer exists in the custom grid shape."));
                    else if (plazaLookup.Contains(entry.blockCell))
                        issues.Add(new CityGeneratorValidationIssue("customPlaces", $"Custom Places: {label} points at block {CityGeneratorGrid.FormatCell(entry.blockCell, displayRowCount)}, which is a plaza block."));
                }
                else
                {
                    bool inGrid = entry.blockCell.x >= 0 && entry.blockCell.x < settings.general.gridWidth
                        && entry.blockCell.y >= 0 && entry.blockCell.y < settings.general.gridHeight;
                    if (!inGrid)
                        issues.Add(new CityGeneratorValidationIssue("customPlaces", $"Custom Places: {label} points at {CityGeneratorGrid.FormatCellOutsideGrid(entry.blockCell, displayRowCount)}, outside the grid ({settings.general.gridHeight} rows x {settings.general.gridWidth} columns)."));
                    else if (plazaLookup.Contains(entry.blockCell))
                        issues.Add(new CityGeneratorValidationIssue("customPlaces", $"Custom Places: {label} points at block {CityGeneratorGrid.FormatCell(entry.blockCell, displayRowCount)}, which is a plaza block."));
                }
            }

            for (int i = 0; i < customPlaces.Count; i++)
            {
                CustomPlaceEntry a = customPlaces[i];
                if (!a.positionAssigned)
                    continue;

                for (int j = i + 1; j < customPlaces.Count; j++)
                {
                    CustomPlaceEntry b = customPlaces[j];
                    if (!b.positionAssigned || a.blockCell != b.blockCell)
                        continue;

                    bool conflicts = a.occupiesFullBlock || b.occupiesFullBlock || a.cornerSlot == b.cornerSlot;
                    if (!conflicts)
                        continue;

                    string labelA = string.IsNullOrEmpty(a.title) ? $"entry {i + 1}" : $"'{a.title}'";
                    string labelB = string.IsNullOrEmpty(b.title) ? $"entry {j + 1}" : $"'{b.title}'";
                    issues.Add(new CityGeneratorValidationIssue("customPlaces", $"Custom Places: {labelA} and {labelB} both claim the same slot in block {CityGeneratorGrid.FormatCell(a.blockCell, displayRowCount)}."));
                }
            }

            for (int i = 0; i < customPlaces.Count; i++)
            {
                CustomPlaceEntry a = customPlaces[i];
                if (string.IsNullOrEmpty(a.title))
                    continue;

                for (int j = i + 1; j < customPlaces.Count; j++)
                {
                    CustomPlaceEntry b = customPlaces[j];
                    if (string.IsNullOrEmpty(b.title) || !string.Equals(a.title.Trim(), b.title.Trim(), System.StringComparison.OrdinalIgnoreCase))
                        continue;

                    issues.Add(new CityGeneratorValidationIssue("customPlaces", $"Custom Places: entries {i + 1} and {j + 1} both use the title '{a.title}' — titles must be unique."));
                }
            }
        }

        /// <summary>
        /// Per-entry blocking checks for Custom Pedestrians (SPEC 12): title, prefab, count >= 1,
        /// at least 2 selected nodes, and the selection forming a single connected component in the
        /// real pedestrian graph -- defence in depth, since the node-graph picker already prevents
        /// building a disconnected selection, but serialized data is validated the same way every
        /// other card's is. Builds its own disposable preview only if the caller didn't already
        /// have one current for these settings (see <see cref="ValidateDetailed"/>).
        /// </summary>
        private static void ValidateCustomPedestrians(CityGeneratorSettings settings, List<CityGeneratorValidationIssue> issues, CityGeneratorPedestrianPreview pedestrianPreview)
        {
            List<CustomPedestrianEntry> customPedestrians = settings.customPedestrians;
            if (customPedestrians.Count == 0)
                return;

            bool ownsPreview = false;
            if (pedestrianPreview == null)
            {
                pedestrianPreview = CityGeneratorPedestrianPreview.Build(settings);
                ownsPreview = true;
            }

            try
            {
                for (int i = 0; i < customPedestrians.Count; i++)
                {
                    CustomPedestrianEntry entry = customPedestrians[i];
                    string label = string.IsNullOrEmpty(entry.title) ? $"entry {i + 1}" : $"'{entry.title}'";

                    if (string.IsNullOrEmpty(entry.title))
                        issues.Add(new CityGeneratorValidationIssue("customPedestrians", $"Custom Pedestrians: entry {i + 1} needs a title."));

                    if (entry.prefab == null)
                        issues.Add(new CityGeneratorValidationIssue("customPedestrians", $"Custom Pedestrians: {label} is missing its prefab."));

                    if (entry.count < 1)
                        issues.Add(new CityGeneratorValidationIssue("customPedestrians", $"Custom Pedestrians: {label} must spawn at least 1 agent (Count is {entry.count})."));

                    List<int> selected = entry.selectedNodeIndices;
                    if (selected == null || selected.Count < 2)
                    {
                        issues.Add(new CityGeneratorValidationIssue("customPedestrians", $"Custom Pedestrians: {label} needs at least 2 connected nodes selected in its grid preview."));
                        continue;
                    }

                    if (!IsSingleConnectedComponent(pedestrianPreview, selected))
                        issues.Add(new CityGeneratorValidationIssue("customPedestrians", $"Custom Pedestrians: {label}'s selected nodes don't form a single connected route — re-trace it in its grid preview."));
                }
            }
            finally
            {
                if (ownsPreview)
                    pedestrianPreview.Dispose();
            }
        }

        // Flood fill from the first selected node, following only the real graph's edges, checking
        // every other selected node is reached -- also treats an out-of-range index (a stale
        // selection from before the graph changed) as disconnected rather than throwing.
        private static bool IsSingleConnectedComponent(CityGeneratorPedestrianPreview preview, List<int> selected)
        {
            var selectedSet = new HashSet<int>(selected);
            if (selectedSet.Count != selected.Count)
                return false; // duplicate indices: not a meaningful route.

            foreach (int index in selectedSet)
            {
                if (index < 0 || index >= preview.NodeCount)
                    return false;
            }

            var visited = new HashSet<int>();
            var stack = new Stack<int>();
            int start = selected[0];
            stack.Push(start);
            visited.Add(start);

            while (stack.Count > 0)
            {
                int current = stack.Pop();
                foreach (int neighbour in preview.GetNode(current).Neighbours)
                {
                    if (selectedSet.Contains(neighbour) && !visited.Contains(neighbour))
                    {
                        visited.Add(neighbour);
                        stack.Push(neighbour);
                    }
                }
            }

            return visited.Count == selectedSet.Count;
        }

        /// <summary>SPEC 25: variants, plaza vegetation, street furniture and spans. All optional: a problem here never blocks generation, except a span hanging too low over the road.</summary>
        private static void ValidateDecoration(CityGeneratorSettings settings, List<CityGeneratorValidationIssue> issues)
        {
            CheckPrefabs("plaza.centerpieceVariants", "Plaza: Centerpiece Variants", settings.plaza.centerpieceVariants);
            CheckPrefabs("plaza.lawnVariants", "Plaza: Lawn Variants", settings.plaza.lawnVariants);
            CheckPrefabs("plaza.benchVariants", "Plaza: Bench Variants", settings.plaza.benchVariants);
            CheckPrefabs("plaza.vegetationPrefabs", "Plaza: Vegetation Prefabs", settings.plaza.vegetationPrefabs);
            CheckPrefabs("props.lampVariants", "Props: Lamp Variants", settings.props.lampVariants);
            CheckPrefabs("props.binVariants", "Props: Bin Variants", settings.props.binVariants);
            if (settings.props.lampPrefab == null && settings.props.lampVariants.Count > 0)
                issues.Add(new CityGeneratorValidationIssue("props.lampVariants", "Props: Lamp Variants are ignored without a Lamp Prefab.", isWarning: true));
            if (settings.props.binPrefab == null && settings.props.binVariants.Count > 0)
                issues.Add(new CityGeneratorValidationIssue("props.binVariants", "Props: Bin Variants are ignored without a Bin Prefab.", isWarning: true));

            for (int i = 0; i < settings.props.furniture.Count; i++)
            {
                StreetFurnitureEntry entry = settings.props.furniture[i];
                CheckPrefab("props.furniture", $"Street Furniture: entry {i + 1}", entry.prefab);
                CheckDistricts("props.furniture", $"Street Furniture: entry {i + 1}", entry.districts);
            }

            for (int i = 0; i < settings.props.spans.Count; i++)
            {
                StreetSpanEntry entry = settings.props.spans[i];
                CheckPrefab("props.spans", $"Street Spans: entry {i + 1}", entry.prefab);
                CheckDistricts("props.spans", $"Street Spans: entry {i + 1}", entry.districts);
                if (entry.prefab == null)
                    continue;

                float clearance = CityGeneratorStreetFurnitureBuilder.ClearanceOverRoad(entry.prefab);
                if (clearance < CityGeneratorConstants.StreetSpanMinClearance)
                    issues.Add(new CityGeneratorValidationIssue("props.spans", $"Street Spans: entry {i + 1} ('{entry.prefab.name}') hangs {clearance:0.0} m above the road; it needs at least {CityGeneratorConstants.StreetSpanMinClearance:0.0} m."));
                foreach (Collider collider in entry.prefab.GetComponentsInChildren<Collider>(true))
                {
                    if (Mathf.Abs(entry.prefab.transform.InverseTransformPoint(collider.transform.TransformPoint(ColliderCenter(collider))).x) < CityGeneratorConstants.StreetWidth / 2f)
                    {
                        issues.Add(new CityGeneratorValidationIssue("props.spans", $"Street Spans: entry {i + 1} ('{entry.prefab.name}') has a Collider over the road; only its posts, on the sidewalks, may have one."));
                        break;
                    }
                }
            }

            void CheckPrefabs(string path, string label, List<GameObject> prefabs)
            {
                for (int i = 0; i < prefabs.Count; i++)
                    CheckPrefab(path, $"{label}: entry {i + 1}", prefabs[i]);
            }

            void CheckPrefab(string path, string label, GameObject prefab)
            {
                if (prefab == null)
                    issues.Add(new CityGeneratorValidationIssue(path, $"{label} is empty and will be skipped.", isWarning: true));
                else if (prefab.GetComponentInChildren<Renderer>() == null)
                    issues.Add(new CityGeneratorValidationIssue(path, $"{label} ('{prefab.name}') has no Renderer in its hierarchy, so its footprint falls back to a fake 0.5m size.", isWarning: true));
            }

            void CheckDistricts(string path, string label, List<string> names)
            {
                foreach (string name in names)
                {
                    if (!settings.districts.Exists(district => CityGeneratorStreetFurnitureBuilder.SameName(district.name, name)))
                        issues.Add(new CityGeneratorValidationIssue(path, $"{label} names the district '{name}', which does not exist.", isWarning: true));
                }
            }
        }

        private static Vector3 ColliderCenter(Collider collider) => collider switch
        {
            BoxCollider box => box.center,
            SphereCollider sphere => sphere.center,
            CapsuleCollider capsule => capsule.center,
            MeshCollider { sharedMesh: not null } mesh => mesh.sharedMesh.bounds.center,
            _ => Vector3.zero,
        };

        /// <summary>Item 10 gap 5: confirms the Move/Sprint/Jump/Look action names configured under Player > Input Actions actually exist in the assigned asset's action map, with the expected control type — a typo here otherwise fails silently at runtime (the action is just never found).</summary>
        private static void ValidateInputActions(CityGeneratorSettings settings, List<CityGeneratorValidationIssue> issues)
        {
            InputActionAsset asset = settings.general.inputActions;
            InputActionMap map = asset.FindActionMap(settings.player.actionMapName);
            if (map == null)
            {
                issues.Add(new CityGeneratorValidationIssue("general.inputActions", $"General: Input Actions asset has no '{settings.player.actionMapName}' action map."));
                return;
            }

            ValidateInputAction(map, settings.player.moveActionName, InputActionType.Value, "player.moveActionName", "Move", issues);
            ValidateInputAction(map, settings.player.sprintActionName, InputActionType.Button, "player.sprintActionName", "Sprint", issues);
            ValidateInputAction(map, settings.player.jumpActionName, InputActionType.Button, "player.jumpActionName", "Jump", issues);
            ValidateInputAction(map, settings.player.lookActionName, InputActionType.Value, "player.lookActionName", "Look", issues);
        }

        private static void ValidateInputAction(InputActionMap map, string actionName, InputActionType expectedType, string settingsPath, string label, List<CityGeneratorValidationIssue> issues)
        {
            InputAction action = map.FindAction(actionName);
            if (action == null)
            {
                issues.Add(new CityGeneratorValidationIssue(settingsPath, $"General: {label} action '{actionName}' was not found in the '{map.name}' action map."));
                return;
            }

            if (action.type != expectedType)
                issues.Add(new CityGeneratorValidationIssue(settingsPath, $"General: {label} action '{actionName}' is a {action.type} action, expected {expectedType}."));
        }

        public static bool Validate(CityGeneratorSettings settings, out List<string> errors)
        {
            bool valid = ValidateDetailed(settings, out List<CityGeneratorValidationIssue> issues);
            errors = new List<string>();
            foreach (CityGeneratorValidationIssue issue in issues)
            {
                if (!issue.isWarning)
                    errors.Add(issue.message);
            }
            return valid;
        }
    }
}
