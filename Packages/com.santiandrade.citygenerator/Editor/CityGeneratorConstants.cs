namespace CityGenerator.Editor
{
    /// <summary>
    /// Layout constants shared by the grid, ground and placement builders.
    /// Sizes/spacing reproduce the geometry of the original hand-built reference city
    /// (46 m blocks on a 56 m pitch), generalised to an arbitrary grid size.
    /// </summary>
    internal static class CityGeneratorConstants
    {
        public const float BlockSize = 46f;
        public const float CellPitch = 56f;
        public const float StreetWidth = CellPitch - BlockSize;

        // Width of the sidewalk band that closes the city at its outer contour: the city always
        // ends in sidewalk, never in bare asphalt, so the perimeter street has a walkable far
        // side exactly like every interior one.
        public const float PerimeterSidewalkWidth = 6f;

        // Ground extent beyond the outermost street axis: the outer half of that street plus the
        // perimeter sidewalk laid on top of it.
        public const float RoadBaseMargin = StreetWidth / 2f + PerimeterSidewalkWidth;
        public const float RoadBaseY = -0.05f;
        public const float SidewalkY = 0.09f;
        public const float MarkingY = 0.012f;

        public const int DashesPerSegment = 4;
        public const int ZebraStripesPerArm = 5;
        public const float ZebraStripeSpacing = 2f;
        // Distance from the intersection centre to the crosswalk, along the arm: half the
        // street width plus the lane offset (TrafficNetwork.laneOffset), i.e. right at the stop line.
        public const float ZebraArmOffset = StreetWidth / 2f + 2.6f;
        // Radius, along the street, within which a dash is skipped near a signalled
        // intersection: covers the crosswalk stripe spread (arm offset ± half the stripe span).
        public const float DashZebraExclusionRadius = ZebraArmOffset + (ZebraStripesPerArm - 1) / 2f * ZebraStripeSpacing;

        public const float GroundDatumY = 0.18f; // top of sidewalks: where buildings/plaza/props/vegetation sit
        public const int MaxBuildingSlotsPerBlock = 4;
        public const float BuildingSlotPitch = 22f;

        public const float PlazaLawnPitch = 22f;
        public const float PlazaLawnFootprint = 20f;
        // 7.5 m from the plaza centre along each diagonal (7.5 / sqrt(2)) — reproduces the
        // reference plaza's four benches sitting between the lawn quadrants.
        public const float PlazaBenchRadius = 5.3033009f;
        // Candidate grid for a lawn quadrant's own vegetation: kept inset from the lawn's
        // footprint edge so trees never spill onto the sidewalk ring around it.
        public const float PlazaLawnVegetationExtent = 8f;
        public const float PlazaLawnVegetationStep = 4f;
        // Plazas use a fraction of the configured vegetation density: their lawn candidate grid
        // is much denser than the street candidates, so the same density value would otherwise
        // pack noticeably more trees inside plazas than along the streets.
        public const float PlazaVegetationDensityFactor = 0.5f;

        // Sidewalk/corner candidates stay outside the building slot area (max radius ~18 m),
        // in the peripheral ring of every 46 m block.
        public const float StreetEdgeInset = 2f;
        public const int StreetEdgePointsPerSide = 3;
        public const int StreetVegetationPointsPerSide = 4;
        public const float BinCornerInset = 2f;

        // Lamps sit right at the true block edge (closer to the curb than other street
        // furniture) so that, on a plaza block, they clear the lawn footprint (which reaches to
        // BlockSize/2 - 2, i.e. 21 m) instead of overlapping it.
        public const float LampEdgeInset = 1f;
        public const int LampPointsPerSide = 3;

        // SPEC 25. Kerb furniture stands between the lamps (0 and +-14.7 m along a side) and closer
        // to the kerb than the pedestrian ring (PedestrianRingInset), so a piece up to 2 m deep
        // never reaches the ring. Crossing furniture stands just before the zebra, past the last lamp.
        public const float KerbFurnitureInset = 1.3f;
        public static readonly float[] KerbFurnitureOffsets = { -11.9f, -9.2f, -6.2f, -2.4f, 2.4f, 6.2f, 9.2f, 11.9f };
        public static readonly float[] CrossingFurnitureOffsets = { -17f, 17f };
        // Beside the cross of paths between the four lawns: distance from the path's axis (the lawn
        // starts 1 m from it) and from the plaza's centre, clear of the centrepiece and the benches.
        public const float PlazaFurniturePathOffset = 2.6f;
        public static readonly float[] PlazaFurnitureDistances = { 9.5f, 13.5f, 17.5f };

        // Spans hang at two points of every street stretch, midway between its lamps.
        public static readonly float[] StreetSpanOffsets = { -7.6f, 7.6f };
        public const float StreetSpanMinClearance = 5.5f;

        // Mixed into the seed for everything SPEC 25 adds, so its random stream is separate from the
        // main one: a city that uses none of it is exactly the city the same seed gave before.
        public const int DecorationSeedSalt = 0x2D5A1F37;

        // Traffic lights stand on the near corner of the sidewalk across the crossing (the far
        // side of the arm, offset sideways like a lane), verified against the reference city:
        // both offsets equal, just past the road's half-width so they never stand on the asphalt.
        public const float TrafficLightCornerOffset = 6.2f;
        public const float TrafficLightStartOffsetMax = 4f;
        public const string VehicleLayerName = "Vehicle";

        // Layers 0-7 are Unity's built-in/reserved slots (Default, TransparentFX, Ignore Raycast,
        // Water, UI, plus a few left unnamed by Unity itself) — auto-creating the Vehicle layer
        // only searches from here up, same convention every other layer-creating tool follows.
        public const int FirstUserLayerIndex = 8;

        // CarAgent has no route planning or congestion avoidance, so once a stretch of road
        // fills up it stays gridlocked. Measured on a 5x5 grid (264 valid spawn nodes): 100
        // vehicles (38%) flowed with the occasional self-resolving crossing conflict, 200 (76%)
        // gridlocked from the first frame. 0.4 keeps a margin below the observed good case.
        public const float VehicleDensityWarningThreshold = 0.4f;

        // CharacterController/PlayerController tuning is now user-configurable (CityGeneratorSettings.player,
        // Player tab in CityGeneratorWindow), applied by CityGeneratorSceneBuilder.ConfigurePlayer.

        public const string PedestrianLayerName = "Pedestrian";

        // Ring sits between the building slot edge (~18 m) and street furniture (StreetEdgeInset
        // ring at 21 m): BlockSize/2 (23) - PedestrianRingInset (3.5) = 19.5 m from block centre.
        // Falls in a gap that's free by construction, so the ring needs no obstacle avoidance
        // against street furniture.
        public const float PedestrianRingInset = 3.5f;

        // Sidewalk nodes sit at sidewalk height (GroundDatumY); crossing nodes at the road
        // surface. The agent has no raycast, so it interpolates Y with MoveTowards between the
        // two datums while walking a crosswalk arm.
        public const float PedestrianRoadY = 0f;

        // Pedestrian pace, jitter, stop behaviour and the animation reference speeds are now
        // user-configurable (CityGeneratorSettings.pedestrianBehaviour, Pedestrians tab in
        // CityGeneratorWindow), applied per-instance by CityGeneratorPedestrianBuilder.BuildPedestrians.
        // PedestrianManager's crowd/staggering tuning lives in CityGeneratorSettings.crowd instead.

        // PedestrianAgent has no jam/gridlock mechanics of its own -- crowding only shows up as
        // local separation (PedestrianManager's boids-style grid), never a stopped agent -- so a
        // much larger fraction of ring nodes can be filled before it reads as overcrowded than
        // the vehicle case (VehicleDensityWarningThreshold, 0.4).
        public const float PedestrianCountWarningThreshold = 0.7f;

        // Grid Width/Height slider bounds, and the fixed canvas size for Custom Grid's
        // "Customize" mode (SPEC 11) -- a custom shape is always edited on a MaxGridSize x
        // MaxGridSize canvas regardless of the previous gridWidth/gridHeight.
        public const int MinGridSize = 1;
        public const int MaxGridSize = 15;

        // SPEC 17: only used when a vehicle carries a dynamic Rigidbody (Enable Physics on).
        // Filters the constant contact of a queue of cars touching bumper-to-bumper at a red
        // light -- a roll below this impulse never triggers CarAgent.Recovering.
        public const float VehicleImpactImpulseThreshold = 400f; // kg.m/s
        public const float VehicleRecoveryAngularVelocitySettle = 0.5f; // rad/s
        public const float VehicleRecoveryUprightDot = 0.98f; // Vector3.Dot(transform.up, Vector3.up)
        public const float VehicleRecoveryMinDuration = 0.5f;
        public const float VehicleRecoveryMaxDuration = 8f;
        public const int VehicleReattachMaxAttempts = 5;
        public const float VehicleReattachRetryInterval = 0.5f;
    }
}
