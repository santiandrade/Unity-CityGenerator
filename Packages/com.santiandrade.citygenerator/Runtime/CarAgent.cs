using System.Collections.Generic;
using UnityEngine;

namespace CityGenerator.Runtime
{
    /// <summary>
    /// Vehicle that travels along the <see cref="TrafficNetwork"/>: follows the lane graph,
    /// picks random turns at each crossing, stops at a traffic light that isn't green,
    /// and keeps its distance from the car ahead. Movement is continuous: it accelerates and
    /// brakes progressively, never teleporting or stopping for good.
    /// </summary>
    [DisallowMultipleComponent]
    public class CarAgent : MonoBehaviour
    {
        [Header("Network")]
        [SerializeField] private TrafficNetwork network;

        [Header("Driving")]
        [SerializeField] private float maxSpeed = 9f;
        [SerializeField] private float acceleration = 5f;
        [SerializeField] private float braking = 14f;
        [Tooltip("Turn speed in degrees per second. Determines the radius of the corners.")]
        [SerializeField] private float turnSpeed = 230f;
        [Tooltip("Fraction of max speed kept while taking a corner.")]
        [SerializeField] private float cornerSpeedFactor = 0.45f;

        [Header("Nodes")]
        [SerializeField] private float arriveRadius = 1.5f;

        [Header("Detection")]
        [SerializeField] private LayerMask vehicleMask = ~0;
        [Tooltip("Independent from vehicleMask: assigned per instance by CityGeneratorPedestrianBuilder, mirroring how vehicleMask is assigned per instance by CityGeneratorTrafficBuilder.")]
        [SerializeField] private LayerMask pedestrianMask;
        [SerializeField] private float sensorRange = 12f;
        [SerializeField] private float sensorRadius = 0.7f;
        [SerializeField] private float minGap = 2.2f;
        [Tooltip("Distance from which the car starts braking for an obstacle or a red light.")]
        [SerializeField] private float brakeDistance = 10f;

        [Header("Unsignalled crossings")]
        [Tooltip("Distance from the stop line at which the car slows down when approaching an unsignalled crossing.")]
        [SerializeField] private float yieldDistance = 12f;

        [Tooltip("Distance from the stop line at which the crossing's priority is claimed.")]
        [SerializeField] private float claimDistance = 5f;

        [SerializeField] private float yieldSpeed = 4.5f;

        [Header("Deadlock recovery")]
        [Tooltip("Seconds stopped before trying to break a nose-to-nose deadlock.")]
        [SerializeField] private float deadlockTimeout = 6f;

        [Tooltip("Seconds a car keeps pushing through once it starts breaking a deadlock.")]
        [SerializeField] private float deadlockBreakDuration = 4f;

        // SPEC 17: own copies of the physics-recovery tuning (not read from
        // CityGeneratorConstants: that class is Editor-only/internal, and every other Runtime
        // script in the tool already keeps its own copy of the numbers it needs).
        private const float VehicleImpactImpulseThreshold = 400f; // kg.m/s
        private const float VehicleRecoveryAngularVelocitySettle = 0.5f; // rad/s
        private const float VehicleRecoveryUprightDot = 0.98f; // Vector3.Dot(transform.up, Vector3.up)
        private const float VehicleRecoveryMinDuration = 0.5f;
        private const float VehicleRecoveryMaxDuration = 8f;
        // Horizontal and vertical speed (m/s) below which a Recovering car counts as having stopped
        // sliding / falling.
        private const float VehicleRecoverySpeedSettle = 0.5f;
        // Distance (m) above or below the road beyond which a Recovering car is clearly off the
        // road surface: wide enough for a car resting on the sidewalk or the kerb (0.18m above
        // the road), well short of the roof of another car or a prop.
        private const float VehicleRecoveryMaxRoadOffset = 0.5f;
        // How far above the road the room check for a large drop starts (see HasRoomAtRoadHeight):
        // above the sidewalk and kerb, so the ground under the car never counts as an obstacle.
        private const float VehicleRoomCheckFloorClearance = 0.3f;
        // Seconds a Recovering car stays free after the last time a dynamic body (the player's
        // car, typically) pushed it.
        private const float VehicleRecoveryContactGrace = 0.5f;
        private const int VehicleReattachMaxAttempts = 5;
        private const float VehicleReattachRetryInterval = 0.5f;
        // Spots tried along the car's heading when the road right under a car stuck above it is
        // taken (see TryFindRoomAtRoadHeight), in steps of the car's own length plus this gap (m):
        // under it, one step back, one ahead, two back, two ahead.
        private const float VehicleReattachSpotGap = 1f;
        private static readonly int[] VehicleReattachSpotSteps = { 0, -1, 1, -2, 2 };

        // SPEC 19: bumper of a physics-mode car (see CheckBumperContact).
        private const float VehicleBumperHoldDuration = 0.5f; // s kept stopped after the contact ends
        private const float VehicleBumperMaxNormalY = 0.5f; // |normal.y| above this is ground/roof, not a bumper hit
        // |Dot(normal, forward)| below this is a side contact (within ~60 degrees of straight on
        // still counts, so a hit on the front corner does).
        private const float VehicleBumperMinNormalForwardDot = 0.5f;

        // Lateral distance from this car's heading beyond which a pedestrian is never in its path
        // (see PedestrianAheadClearanceFromGrid); SPEC 20 (c) also sizes the grid query with it.
        private const float PedestrianLateralCutoff = 1.6f;

        // SPEC 19: same sensor origin every other forward sensor here measures from (2.2m ahead of
        // the car's centre, 0.9m up), so minGap means the same thing for a TrafficObstacle.
        private const float SensorOriginOffset = 2.2f;
        private const float SensorHeight = 0.9f;

        private readonly RaycastHit[] pedestrianHits = new RaycastHit[16];
        // Sized generously above the old SphereCast sensor's 16: VehicleAheadClearance now scans
        // every vehicle within the full sensorRange of this car's own position (see its comment),
        // which in a dense jam can genuinely have more than 16 vehicles in range at once.
        private readonly Collider[] overlaps = new Collider[32];
        private readonly Collider[] pedestrianOverlaps = new Collider[16];
        // Resolved lazily on first use (not OnEnable): a generated vehicle's OnEnable fires during
        // generation itself, before CityGeneratorPedestrianBuilder has created this GameObject --
        // vehicles are built first. By the time Play actually starts and the sensor first runs, the
        // full scene (including this) exists.
        private PedestrianRoadProximityGrid pedestrianRoadProximity;
        private Renderer visibilityRenderer;
        // SPEC 20 (d): a city without pedestrians has no grid, and searching the whole scene for it
        // on every sensor run was a per-car, per-step FindAnyObjectByType.
        private float nextProximityLookupTime;
        private const float ProximityLookupRetryInterval = 1f;
        private readonly List<PedestrianAgent> pedestrianQueryResults = new();

        // SPEC 20 (b)/(c): sensor shortcuts that skip work which cannot change the result. On by
        // default; internal so the tests can compare the same city with and without them.
        internal static bool VehicleSensorShortcut = true;
        internal static bool PedestrianSensorShortcut = true;

        // SPEC 20 (b), tests only: when set, every skipped OverlapSphere is still run (without side
        // effects) and any car it would have braked for is described in ShortcutMisses.
        internal static bool VerifyVehicleShortcut;
        internal static readonly List<string> ShortcutMisses = new();

        // SPEC 20 (b): distance beyond sensorRange from its target node at which nothing but its
        // own lane segment can be within a car's forward sensor -- covers the overhang of a long
        // vehicle on the next segment (the overlap test uses its collider surface, the "ahead"
        // test its centre) and arriveRadius.
        private const float MidBlockMargin = 8f;

        // SPEC 20 (b): distance from the centre of the crossing a car has just left beyond which no
        // car still inside that crossing (half the 10 m street) can have its centre ahead of this
        // one, even a long vehicle (half-length up to ~5 m), with a margin.
        private const float CrossingClearDistance = 12f;

        // SPEC 20 (b): cars that left TrafficLaneOccupancy without being disabled (Recovering),
        // the only ones the mid-block shortcut could otherwise miss. Normally empty.
        private static readonly List<CarAgent> RecoveringCars = new();

        // Own identifier for crossing reservations; 0 means "crossing free".
        private static int nextCarId = 1;

        // Every generated vehicle instance carries exactly one collider on its root — either the
        // prefab's own, or a proxy added by CityGeneratorColliderUtility.EnsureNonTriggerCollider
        // when the prefab has none there (even if it has one deeper in its hierarchy: a collider
        // buried in a child would otherwise never be found here, and never match this instance's
        // own layer either, making the vehicle invisible to every other car's sensor) — so looking
        // up the CarAgent for a sensor hit by GetComponentInParent every frame, for every hit, for
        // every car is needless hierarchy walking: register/deregister against the collider's
        // instance ID instead. Reset on domain-reload-disabled Play sessions too (see ResetCarIdCounter).
        private static readonly Dictionary<EntityId, CarAgent> ColliderRegistry = new();

        private Collider ownCollider;
        private TrafficManager trafficManager;
        private int targetNode = -1;
        // Node the vehicle most recently departed from -- together with targetNode, identifies the
        // directed lane segment it currently occupies in TrafficNetwork.LaneOccupancy. -1 before
        // the first segment is known (nothing to report as "departed from" yet).
        private int fromNode = -1;
        private int reservedIntersection = -1;
        private int carId;
        private float speed;
        private float distanceTravelled;
        private float stoppedTime;
        // Cached result of the forward sensor, reused on frames TrafficManager skips it for a
        // car far from the camera (see TrafficManager.staggerDistance).
        private float lastAheadClearance = float.MaxValue;
        // Same staggering as lastAheadClearance: refreshed only on frames TrafficManager runs
        // the sensor for this car (see TrafficManager.staggerDistance).
        private float lastPedestrianClearance = float.MaxValue;
        // Same staggering again, for ObstacleAheadClearance (SPEC 19).
        private float lastObstacleClearance = float.MaxValue;
        private StopReason stopReason;
        // Previous frame's reason: the current one is still being computed while the
        // forward sensor runs, so the deadlock check has to look at the last known value.
        private StopReason lastStopReason;
        // Latched deadlock override. It has to outlive stoppedTime, which resets the moment the
        // car pulls away: keying the override on stoppedTime alone made it cancel itself one frame
        // after it started working, and the pair crawled forward centimetre by centimetre instead.
        private float breakingDeadlockUntil;
        private bool approachingUnsignalled;

        // SPEC 17: null when Enable Physics was off at generation time -- detected once in
        // OnEnable by GetComponent<Rigidbody>(), never read from a settings flag (this component
        // doesn't know CityGeneratorSettings). Any Rigidbody on this GameObject activates physics
        // mode, whoever put it there.
        private Rigidbody rb;
        private PhysicsState physicsState;
        private float recoveringSince;
        // Last Time.time a dynamic, non-CarAgent body touched this car while Recovering.
        private float lastPushedTime = float.NegativeInfinity;
        private int reattachAttempts;
        private float nextReattachAttemptTime;
        // SPEC 19: Time.time until which the bumper keeps this car stopped, and the local z from
        // which a contact point counts as being on its front (front quarter of its own collider).
        private float bumperBlockedUntil;
        private float bumperFrontZ;
        // SPEC 19: half the car's own width, for ObstacleAheadClearance's side rays.
        private float sensorHalfWidth;

        /// <summary>Reason the vehicle is braking, useful for debugging jams.</summary>
        public enum StopReason
        {
            None,
            TrafficLight,
            Priority,
            VehicleAhead
        }

        /// <summary>Driving state when the vehicle has a dynamic Rigidbody (Enable Physics on
        /// generation). A vehicle with no Rigidbody never leaves an implicit "cinematic" mode and
        /// never reads this.</summary>
        private enum PhysicsState
        {
            /// <summary>Driving normally: CarAgent owns the Rigidbody's velocity/rotation every
            /// FixedUpdate, gravity off, Y position frozen -- the physical equivalent of today's
            /// y = 0f.</summary>
            Driving,
            /// <summary>An impact released the Rigidbody: gravity on, Y unfrozen, all driving
            /// logic suspended, engine physics free to move/rotate it until it settles.</summary>
            Recovering
        }

        public float Speed => speed;
        /// <summary>Identifier used for crossing reservations and to break ties in deadlocks.</summary>
        public int CarId => carId;
        public int TargetNode => targetNode;
        /// <summary>Node the car last departed from, -1 until it reaches its first node (or after
        /// re-attaching from Recovering). Together with <see cref="TargetNode"/>, its lane segment.</summary>
        public int FromNode => fromNode;
        public float MaxSpeed => maxSpeed;
        public int ReservedIntersection => reservedIntersection;
        public float DistanceTravelled => distanceTravelled;
        /// <summary>Seconds it has been continuously stopped for.</summary>
        public float StoppedTime => stoppedTime;
        public StopReason CurrentStopReason => stopReason;
        /// <summary>Root-level proxy collider assigned by CityGeneratorColliderUtility, read by
        /// another CarAgent's <see cref="VehicleAheadClearance"/> lane-occupancy fast path to
        /// measure real surface distance instead of raw center-to-center distance.</summary>
        public Collider OwnCollider => ownCollider;
        /// <summary>Whether this instance was generated with Enable Physics on (a non-kinematic
        /// Rigidbody sits on this GameObject). Read by TrafficManager to route it to FixedUpdate
        /// instead of Update.</summary>
        public bool HasPhysics => rb != null;

        /// <summary>
        /// SPEC 20: whether this physics-mode car is a dynamic body right now. False while
        /// TrafficManager's physics LOD keeps it kinematic (beyond its physicsRadius from the
        /// focus); always false for a kinematic-mode car (no Rigidbody).
        /// </summary>
        public bool IsPhysicsSimulated => rb != null && !kinematicByLod;

        // SPEC 20: cached mirror of rb.isKinematic, which only the physics LOD sets, so neither the
        // LOD loop nor Tick asks the engine for it.
        private bool kinematicByLod;

        /// <summary>SPEC 20: whether any camera renders this car (its first renderer), for
        /// TrafficManager's visibility staggering. True when it has no renderer at all.</summary>
        public bool IsVisible => visibilityRenderer == null || visibilityRenderer.isVisible;

        // Counter reset for Play sessions with Domain Reload disabled, where a static field
        // otherwise keeps growing across sessions and breaks the carId tie-break in IsDeadlockedWith.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCarIdCounter()
        {
            nextCarId = 1;
            ColliderRegistry.Clear();
            RecoveringCars.Clear();
            VehicleSensorShortcut = true;
            PedestrianSensorShortcut = true;
            VerifyVehicleShortcut = false;
            ShortcutMisses.Clear();
        }

        private void OnEnable()
        {
            ownCollider = GetComponent<Collider>();
            if (visibilityRenderer == null)
                visibilityRenderer = GetComponentInChildren<Renderer>();
            if (ownCollider != null)
                ColliderRegistry[ownCollider.GetEntityId()] = this;

            BoxCollider ownBox = ownCollider as BoxCollider;
            sensorHalfWidth = ownBox != null
                ? Mathf.Max(sensorRadius, ownBox.size.x * 0.5f * Mathf.Abs(transform.lossyScale.x))
                : sensorRadius;

            rb = GetComponent<Rigidbody>();
            if (rb != null)
            {
                // Front quarter of the root proxy collider, in the same local space
                // InverseTransformPoint returns (the collider sits on this GameObject).
                bumperFrontZ = ownBox != null ? ownBox.center.z + ownBox.size.z * 0.25f : 0.5f;

                // Set explicitly here, before Tick ever runs, rather than trusting the builder's
                // configuration: AddComponent<Rigidbody>() defaults useGravity to true, so without
                // this the car would fall for the one frame between generation and this component
                // first ticking.
                physicsState = PhysicsState.Driving;
                EnterDrivingPhysics();

                // Only a Rigidbody-mode vehicle registers: with Enable Physics off nothing is
                // paired and the physics scene stays exactly as it was before SPEC 17. See
                // VehiclePedestrianCollisionFilter for why this is a per-pair ignore and not a
                // layer-matrix entry.
                VehiclePedestrianCollisionFilter.RegisterVehicle(ownCollider);
            }

            if (network == null)
            {
                network = FindAnyObjectByType<TrafficNetwork>();
            }

            // Ticked centrally by TrafficManager rather than through this component's own Update
            // (see the technical review, A.7). Resolved through the network (set on the same
            // GameObject as the manager by CityGeneratorTrafficBuilder.AddManagerComponent)
            // instead of a global static Instance, so multiple cities/networks coexisting in the
            // same scene never share, or fight over, a single manager. Falls back to
            // finding/creating one so a CarAgent dropped into a scene outside the generator still
            // drives. Register is idempotent (TrafficManager.agents is a HashSet), so re-enabling
            // an already-registered agent here is harmless.
            trafficManager = network != null && network.Manager != null ? network.Manager : FindAnyObjectByType<TrafficManager>();
            if (trafficManager == null)
            {
                trafficManager = new GameObject("TrafficManager").AddComponent<TrafficManager>();
            }
            trafficManager.Register(this);

            // SPEC 20: a car that was disabled (OnDisable left its segment) and is enabled again
            // goes straight back into its segment's occupancy instead of waiting for its next
            // node: until then the cars behind it would only see it through the physics fallback,
            // which the mid-block shortcut skips. Start does the first Enter (targetNode < 0 here).
            if (network != null && network.LaneOccupancy != null && targetNode >= 0 && physicsState == PhysicsState.Driving)
                network.LaneOccupancy.Enter(this, fromNode, targetNode);
            else if (rb != null && physicsState == PhysicsState.Recovering && !RecoveringCars.Contains(this))
                RecoveringCars.Add(this);
        }

        private void OnDisable()
        {
            if (ownCollider != null)
                ColliderRegistry.Remove(ownCollider.GetEntityId());
            VehiclePedestrianCollisionFilter.UnregisterVehicle(ownCollider);
            if (trafficManager != null)
            {
                trafficManager.Unregister(this);
                trafficManager = null;
            }
            if (network != null && network.LaneOccupancy != null && targetNode >= 0)
                network.LaneOccupancy.Leave(this, fromNode, targetNode);
            RecoveringCars.Remove(this);
        }

        private void Start()
        {
            if (network == null)
            {
                network = FindAnyObjectByType<TrafficNetwork>();
            }

            if (network == null)
            {
                Debug.LogError($"{name}: no TrafficNetwork found in the scene.", this);
                enabled = false;
                return;
            }

            carId = nextCarId++;
            // SPEC 20: a car relocated before its first Start already knows its segment.
            if (targetNode < 0)
                targetNode = network.FindNodeAhead(transform.position, transform.forward);
            if (targetNode < 0)
            {
                Debug.LogError($"{name}: no network node found ahead of the vehicle.", this);
                enabled = false;
                return;
            }

            network.LaneOccupancy?.Enter(this, fromNode, targetNode);
        }

        /// <summary>
        /// Advances this vehicle by <paramref name="dt"/>. Called once per frame by
        /// <see cref="TrafficManager"/> for every registered car, instead of through this
        /// component's own Update. When <paramref name="runSensor"/> is false the forward-sensor
        /// SphereCast is skipped and the previous frame's clearance is reused — TrafficManager
        /// only does this for cars far from the camera once enough cars are registered.
        /// </summary>
        public void Tick(float dt, bool runSensor)
        {
            if (physicsState == PhysicsState.Recovering)
            {
                TickRecovering(dt);
                return;
            }

            TrafficNetwork.Node node = network.GetNode(targetNode);

            Vector3 toTarget = node.Position - transform.position;
            toTarget.y = 0f;
            float distance = toTarget.magnitude;

            lastStopReason = stopReason;
            stopReason = StopReason.None;
            approachingUnsignalled = false;

            float clearance = float.MaxValue;
            if (node.IsEntry)
            {
                clearance = IntersectionClearance(node, distance);
            }

            if (runSensor)
            {
                using (TrafficManager.SensorsMarker.Auto())
                {
                    using (TrafficManager.VehicleSensorMarker.Auto())
                        lastAheadClearance = VehicleAheadClearance();
                    using (TrafficManager.PedestrianSensorMarker.Auto())
                        lastPedestrianClearance = PedestrianAheadClearance();
                    using (TrafficManager.ObstacleSensorMarker.Auto())
                        lastObstacleClearance = ObstacleAheadClearance();
                }
            }

            // A detected pedestrian or TrafficObstacle is treated exactly like a car ahead: same
            // progressive braking, no dedicated StopReason or state of its own.
            float aheadClearance = Mathf.Min(Mathf.Min(lastAheadClearance, lastPedestrianClearance), lastObstacleClearance);

            // SPEC 19: a physics car already pushing a dynamic body with its front stops dead --
            // see CheckBumperContact. Never true for a kinematic car (no collision callbacks).
            bool bumperBlocked = rb != null && Time.time < bumperBlockedUntil;
            if (bumperBlocked)
            {
                aheadClearance = 0f;
            }

            if (aheadClearance < clearance)
            {
                clearance = aheadClearance;
                stopReason = StopReason.VehicleAhead;
            }

            ReleaseStaleReservation(node);
            ReleaseReservationWhileBlocked();

            // Target speed: the maximum, trimmed down when approaching an obstacle and on corners.
            float targetSpeed = maxSpeed;
            if (clearance < brakeDistance)
            {
                targetSpeed = maxSpeed * Mathf.Clamp01(clearance / brakeDistance);
            }

            if (approachingUnsignalled)
            {
                targetSpeed = Mathf.Min(targetSpeed, yieldSpeed);
            }

            // Steering runs even while stopped, on purpose: a car waiting at a crossing lines
            // itself up with the exit it picked, so when it pulls away it tracks its own lane
            // instead of swinging wide through the middle of the crossing and into oncoming traffic.
            Quaternion rotation = transform.rotation;
            if (distance > 0.05f)
            {
                Vector3 desired = toTarget / distance;
                float turn = Vector3.Angle(transform.forward, desired);
                if (turn > 25f)
                {
                    targetSpeed = Mathf.Min(targetSpeed, maxSpeed * cornerSpeedFactor);
                }

                rotation = Quaternion.RotateTowards(transform.rotation,
                    Quaternion.LookRotation(desired, Vector3.up), turnSpeed * dt);
            }

            if (clearance < 0.4f)
            {
                targetSpeed = 0f;
            }

            float rate = targetSpeed > speed ? acceleration : braking;
            speed = Mathf.MoveTowards(speed, targetSpeed, rate * dt);
            if (bumperBlocked)
            {
                // Already in contact: the braking ramp would mean pushing on for most of a second.
                speed = 0f;
            }

            float step = speed * dt;
            distanceTravelled += step;
            stoppedTime = speed < 0.3f ? stoppedTime + dt : 0f;

            if (rb != null)
            {
                // Y position is already frozen by the Rigidbody's constraints (see
                // EnterDrivingPhysics), so unlike the kinematic path below there's no y = 0f to
                // apply by hand.
                if (kinematicByLod)
                {
                    // SPEC 20 physics LOD: a kinematic body is moved, not driven by velocity. Y is
                    // left as it is, like the frozen Y of the dynamic case.
                    rb.MovePosition(rb.position + (rotation * Vector3.forward) * step);
                    rb.MoveRotation(rotation);
                }
                else
                {
                    rb.MoveRotation(rotation);
                    rb.linearVelocity = (rotation * Vector3.forward) * speed;
                }
            }
            else
            {
                // Uses the just-computed rotation's forward, not transform.forward: matches the
                // original behaviour where rotation was applied before this was read.
                Vector3 position = transform.position + (rotation * Vector3.forward) * step;
                position.y = 0f;
                transform.SetPositionAndRotation(position, rotation);
            }

            if (distance < arriveRadius)
            {
                AdvanceToNextNode();
            }
        }

        /// <summary>
        /// Detects an impact hard enough to break driving behaviour: filters out the constant,
        /// low-impulse contact of a queue of cars touching bumper-to-bumper at a red light, which
        /// would otherwise put the whole queue into Recovering and stop it respecting lights.
        /// Only vehicles in physics mode, currently Driving, react at all -- kinematic vehicles
        /// have no Rigidbody to receive OnCollisionEnter from in the first place.
        ///
        /// SPEC 17: a person never knocks a car out of Driving, whatever the impulse says. A
        /// pedestrian is a static collider moved by transform (see PedestrianAgent) and the player
        /// is a CharacterController, so PhysX reports the contact with an effectively infinite mass
        /// on the other side -- far above the threshold, and the car was then released to physics
        /// and visibly dragged by whoever walked into it. VehiclePedestrianCollisionFilter already
        /// suppresses the NPC contact entirely; this check covers everything it deliberately leaves
        /// colliding (the player, and any user object on the pedestrian layer).
        ///
        /// SPEC 19: a contact below the threshold is not ignored outright any more -- it goes
        /// through the same bumper check as <see cref="OnCollisionStay"/>.
        /// </summary>
        private void OnCollisionEnter(Collision collision)
        {
            if (rb == null)
                return;

            using var _ = TrafficManager.CollisionCallbacksMarker.Auto();

            if (physicsState == PhysicsState.Recovering)
            {
                RecordRecoveryPush(collision);
                return;
            }

            if (collision.impulse.magnitude < VehicleImpactImpulseThreshold)
            {
                CheckBumperContact(collision);
                return;
            }

            if (IsPedestrianContact(collision.collider))
                return;

            EnterRecovering();
        }

        /// <summary>
        /// SPEC 19: a sustained contact never raises another OnCollisionEnter, so a car that
        /// re-attached while already touching something -- or simply drove into it below the
        /// impact threshold -- would otherwise keep imposing its velocity on it every physics
        /// step and drag it along, whatever its mass. Only a Rigidbody-mode car in Driving cares;
        /// a kinematic car (no Rigidbody) can still receive this from a user's dynamic body and
        /// must ignore it. While Recovering, a sustained push only postpones re-attaching (see
        /// <see cref="RecordRecoveryPush"/>).
        /// </summary>
        private void OnCollisionStay(Collision collision)
        {
            if (rb == null)
                return;

            using var _ = TrafficManager.CollisionCallbacksMarker.Auto();

            if (physicsState == PhysicsState.Recovering)
            {
                RecordRecoveryPush(collision);
                return;
            }

            CheckBumperContact(collision);
        }

        /// <summary>
        /// Whether the other side of a contact is a body this car could drag along: a
        /// non-kinematic Rigidbody that isn't this car or another CarAgent. Static geometry and
        /// kinematic bodies can't be dragged, and car-versus-car belongs to the sensor and the
        /// deadlock rules (see CheckBumperContact).
        /// </summary>
        private bool IsDraggableBody(Collision collision)
        {
            Rigidbody other = collision.rigidbody;
            if (other == null || other.isKinematic || other == rb)
                return false;

            return !other.TryGetComponent(out CarAgent _);
        }

        /// <summary>
        /// While Recovering, a dynamic body still pushing this car (the player's car, typically)
        /// keeps it free: re-attaching mid-push turned it straight into a wall, since Driving
        /// imposes its velocity and the bumper then holds it at zero. Another CarAgent never
        /// counts -- two wrecked cars resting against each other would otherwise keep each other
        /// in Recovering for good.
        /// </summary>
        private void RecordRecoveryPush(Collision collision)
        {
            if (IsDraggableBody(collision) && !IsPedestrianContact(collision.collider))
                lastPushedTime = Time.time;
        }

        /// <summary>
        /// Stops this car (see <see cref="bumperBlockedUntil"/>, read by Tick) when its front is
        /// pushing a dynamic Rigidbody it could drag along. Deliberately narrow:
        /// - only a non-kinematic Rigidbody counts: static geometry and kinematic bodies cannot be
        ///   dragged, and stopping for them would leave a car that brushed a wall after Recovering
        ///   parked against it for good;
        /// - never another CarAgent: car-versus-car is the sensor's and the deadlock rules' job,
        ///   and the head-on deadlock break relies on one car pushing through -- two physics cars
        ///   nose to nose would otherwise stop each other forever;
        /// - never a pedestrian (VehiclePedestrianCollisionFilter and the pedestrian sensor own
        ///   that, and a person never changes a car's driving state);
        /// - only a contact on the front quarter of the car whose normal is roughly horizontal and
        ///   roughly along the car's length, so ground contact, a hit from behind or a side scrape
        ///   -- even one along the flank right next to the nose -- never stops it.
        /// </summary>
        private void CheckBumperContact(Collision collision)
        {
            if (!IsDraggableBody(collision))
                return;

            bool frontContact = false;
            int count = collision.contactCount;
            for (int i = 0; i < count; i++)
            {
                ContactPoint contact = collision.GetContact(i);
                if (Mathf.Abs(contact.normal.y) > VehicleBumperMaxNormalY)
                    continue;

                if (transform.InverseTransformPoint(contact.point).z < bumperFrontZ)
                    continue;

                // The front quarter also includes the first metre or so of each flank: without
                // this, a gentle scrape along the side near the nose stopped the car dead.
                if (Mathf.Abs(Vector3.Dot(contact.normal, transform.forward)) < VehicleBumperMinNormalForwardDot)
                    continue;

                frontContact = true;
                break;
            }

            if (!frontContact || IsPedestrianContact(collision.collider))
                return;

            bumperBlockedUntil = Time.time + VehicleBumperHoldDuration;
        }

        /// <summary>
        /// Whether a contact comes from a person rather than from a vehicle or scenery. Checks the
        /// pedestrian layer first (the sensor mask assigned per instance, which covers every
        /// generated pedestrian and the player) and only then walks the hierarchy, for a user
        /// pedestrian prefab whose own deeper collider -- left untouched by the tool's collider
        /// policy, so never on that layer -- is what actually made contact. The walk is reached
        /// only on a contact already above the impulse threshold, or one with a dynamic
        /// non-CarAgent body (bumper, Recovering push), so it never runs on the routine
        /// bumper-to-bumper touching of a queue.
        /// </summary>
        private bool IsPedestrianContact(Collider other)
        {
            if (other == null)
                return false;

            if ((pedestrianMask.value & (1 << other.gameObject.layer)) != 0)
                return true;

            return other.GetComponentInParent<PedestrianAgent>() != null;
        }

        /// <summary>
        /// Applies the Driving regime to the Rigidbody: no gravity, Y position frozen alongside
        /// the rotation constraints the builder already set, so a car conducting normally with
        /// physics on behaves exactly like the kinematic y = 0f case. Called both from OnEnable
        /// (first drive) and when re-engaging after Recovering.
        /// </summary>
        private void EnterDrivingPhysics()
        {
            rb.useGravity = false;
            rb.constraints |= RigidbodyConstraints.FreezePositionY;
        }

        /// <summary>
        /// Releases the Rigidbody to the engine's own physics: suspends all driving logic, frees
        /// gravity/Y position, and gives up the crossing reservation and lane-occupancy segment
        /// exactly as ReleaseReservationWhileBlocked/AdvanceToNextNode.Leave already do elsewhere --
        /// an accident that kept either would block that crossing/lane indefinitely, reproducing
        /// the five-minute deadlock CLAUDE.md documents, by another path.
        /// </summary>
        /// <summary>
        /// SPEC 20: puts this car on the street segment (<paramref name="from"/>,
        /// <paramref name="to"/>) -- see <see cref="TrafficNetwork.GetLaneSegment"/> -- at fraction
        /// <paramref name="t"/> of its length, facing along it, as if it had just driven there:
        /// leaves the occupancy of the segment it was on and enters the new one, gives up any
        /// crossing reservation, and starts again from a moderate speed (maxSpeed x
        /// cornerSpeedFactor) with no stop, deadlock or bumper state left over. A Recovering car
        /// goes back to Driving. Works on an inactive car too (the occupancy is entered when it is
        /// enabled). Returns false, changing nothing, when the pair is not a street segment. Placing
        /// it where it does not overlap another car is the caller's job (see
        /// <see cref="TrafficLaneOccupancy.GetGap"/>).
        /// </summary>
        public bool Relocate(int from, int to, float t)
        {
            if (network == null)
                network = FindAnyObjectByType<TrafficNetwork>();
            if (network == null || !network.IsLaneSegment(from, to))
                return false;

            bool registered = isActiveAndEnabled && targetNode >= 0 && physicsState == PhysicsState.Driving;
            if (registered)
                network.LaneOccupancy?.Leave(this, fromNode, targetNode);
            if (reservedIntersection >= 0)
            {
                network.Release(reservedIntersection, carId);
                reservedIntersection = -1;
            }
            RecoveringCars.Remove(this);

            Vector3 start = network.GetNode(from).Position;
            Vector3 end = network.GetNode(to).Position;
            Vector3 direction = end - start;
            direction.y = 0f;
            Quaternion rotation = Quaternion.LookRotation(direction.sqrMagnitude > 0.0001f ? direction.normalized : Vector3.forward, Vector3.up);
            Vector3 position = Vector3.Lerp(start, end, Mathf.Clamp01(t));
            position.y = 0f;

            fromNode = from;
            targetNode = to;
            speed = maxSpeed * cornerSpeedFactor;
            stoppedTime = 0f;
            breakingDeadlockUntil = 0f;
            bumperBlockedUntil = 0f;
            stopReason = StopReason.None;
            lastStopReason = StopReason.None;
            approachingUnsignalled = false;
            lastAheadClearance = float.MaxValue;
            lastPedestrianClearance = float.MaxValue;
            lastObstacleClearance = float.MaxValue;
            reattachAttempts = 0;

            transform.SetPositionAndRotation(position, rotation);
            if (rb != null)
            {
                if (physicsState == PhysicsState.Recovering)
                {
                    physicsState = PhysicsState.Driving;
                    EnterDrivingPhysics();
                }
                rb.position = position;
                rb.rotation = rotation;
                rb.angularVelocity = Vector3.zero;
                if (!kinematicByLod)
                    rb.linearVelocity = rotation * Vector3.forward * speed;
            }
            physicsState = PhysicsState.Driving;

            if (isActiveAndEnabled)
                network.LaneOccupancy?.Enter(this, fromNode, targetNode);
            return true;
        }

        /// <summary>
        /// SPEC 20, called by TrafficManager's physics LOD: switches this physics-mode car between
        /// a dynamic body (normal SPEC 17 driving) and a kinematic one moved with MovePosition.
        /// Kinematic bodies generate no contacts with each other or with static geometry, so a far
        /// queue stops costing anything in the solver. Going back to dynamic carries the current
        /// driving speed over as velocity, so the car never jumps. Ignored without a Rigidbody and
        /// while Recovering (a knocked car must stay free until it re-attaches).
        ///
        /// Going back to dynamic is deferred while the car overlaps another car: kinematic cars
        /// pass through each other, and a dynamic body that wakes up inside another one is pushed
        /// out by the solver, which with this car's frozen X/Z rotation means straight up onto the
        /// other car's roof. It stays kinematic and the physics LOD asks again on its next pass
        /// (IsPhysicsSimulated is still false), by when the queue has usually pulled apart.
        /// </summary>
        public void SetPhysicsSimulated(bool simulated)
        {
            if (rb == null || physicsState != PhysicsState.Driving || kinematicByLod == !simulated)
                return;
            if (simulated && OverlapsAnotherCar())
                return;

            kinematicByLod = !simulated;
            if (simulated)
            {
                rb.isKinematic = false;
                rb.linearVelocity = transform.forward * speed;
                rb.angularVelocity = Vector3.zero;
            }
            else
            {
                rb.isKinematic = true;
            }
        }

        private void EnterRecovering()
        {
            // SPEC 20: an impact always frees the car, even if the physics LOD had it kinematic.
            if (kinematicByLod)
            {
                kinematicByLod = false;
                rb.isKinematic = false;
            }

            physicsState = PhysicsState.Recovering;
            recoveringSince = Time.time;
            lastPushedTime = float.NegativeInfinity;
            // SPEC 19: not driving any more. On re-attach the driving speed is taken from how the
            // car is actually moving by then (see TryReattach) -- keeping the pre-impact speed made
            // it shoot straight back into whatever it had just hit.
            speed = 0f;
            bumperBlockedUntil = 0f;
            reattachAttempts = 0;
            nextReattachAttemptTime = 0f;

            if (reservedIntersection >= 0)
            {
                network.Release(reservedIntersection, carId);
                reservedIntersection = -1;
            }
            if (targetNode >= 0)
                network.LaneOccupancy?.Leave(this, fromNode, targetNode);
            if (!RecoveringCars.Contains(this))
                RecoveringCars.Add(this);

            rb.useGravity = true;
            rb.constraints &= ~RigidbodyConstraints.FreezePositionY;
        }

        /// <summary>
        /// While Recovering, waits for the Rigidbody to settle before re-attaching to the network,
        /// with a minimum and a maximum safety duration so it neither exits mid-tumble nor waits
        /// forever. Ticked from FixedUpdate via TrafficManager, same as the Driving path, since a
        /// physics vehicle's motion is only meaningful there.
        ///
        /// Settled means low angular velocity, close to upright, sliding below
        /// VehicleRecoverySpeedSettle, no longer moving up or down (same threshold), within
        /// VehicleRecoveryMaxRoadOffset of the road height, and no dynamic body pushing it for
        /// VehicleRecoveryContactGrace. The builder freezes X/Z rotation, so a car is always
        /// upright and usually spins slowly: with only the first two conditions it re-attached as
        /// soon as the minimum duration was up -- still sliding at several m/s, and Driving
        /// stopped it dead on the spot (or held it as a wall while the player kept pushing); or
        /// still in the air, thrown up by the hit or resting on another car's roof, and Driving
        /// froze it at that height for good. The maximum duration counts from the last push, so
        /// a car the player keeps shoving stays free for as long as the shoving lasts; when it
        /// runs out the car re-attaches settled or not, and TryReattach puts it back at road
        /// height.
        /// </summary>
        private void TickRecovering(float dt)
        {
            float elapsed = Time.time - recoveringSince;
            Vector3 velocity = rb.linearVelocity;
            float verticalSpeed = velocity.y;
            velocity.y = 0f;
            bool pushedRecently = Time.time - lastPushedTime < VehicleRecoveryContactGrace;
            bool settled = rb.angularVelocity.magnitude < VehicleRecoveryAngularVelocitySettle
                            && Vector3.Dot(transform.up, Vector3.up) > VehicleRecoveryUprightDot
                            && velocity.sqrMagnitude < VehicleRecoverySpeedSettle * VehicleRecoverySpeedSettle
                            && Mathf.Abs(verticalSpeed) < VehicleRecoverySpeedSettle
                            && Mathf.Abs(rb.position.y - RoadHeight) < VehicleRecoveryMaxRoadOffset
                            && !pushedRecently;

            if (elapsed < VehicleRecoveryMinDuration)
                return;
            float sinceLastDisturbance = Time.time - Mathf.Max(recoveringSince, lastPushedTime);
            if (!settled && sinceLastDisturbance < VehicleRecoveryMaxDuration)
                return;

            TryReattach();
        }

        /// <summary>
        /// Straightens the vehicle upright (keeping its current yaw), puts it back at road height
        /// (or, if it is still well above the road with something solid under it, keeps it free
        /// and tries again later -- see HasRoomAtRoadHeight) and looks for a network node ahead of
        /// its resting position/heading -- the same FindNodeAhead call Start already uses for the
        /// initial attach. Retries a bounded number of times, spaced out in time (the car
        /// may still be settling), before giving up via the same enabled = false fallback
        /// AdvanceToNextNode already uses for a genuine Custom Grid dead end.
        /// </summary>
        private void TryReattach()
        {
            if (Time.time < nextReattachAttemptTime)
                return;

            Vector3 forward = transform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.0001f)
                forward = Vector3.forward;
            Quaternion uprightRotation = Quaternion.LookRotation(forward.normalized, Vector3.up);
            transform.rotation = uprightRotation;

            // Driving freezes the height the car has now, so it must go back to the road first. A
            // large drop (only the maximum duration gets here with one: the settle check demands
            // the road height) needs room down there, never burying the car in what it rests on.
            // Right under it is tried first, then a few spots along its heading
            // (TryFindRoomAtRoadHeight): a car riding on the roof of another car that keeps
            // driving always has that car under it, and waited for room there for good. With no
            // room anywhere it stays free and tries again later. Not counted as a failed attempt
            // -- the car is fine, just not down yet.
            Vector3 roadPosition = rb.position;
            float roadHeight = RoadHeight;
            bool largeDrop = Mathf.Abs(roadPosition.y - roadHeight) >= VehicleRecoveryMaxRoadOffset;
            roadPosition.y = roadHeight;
            if (largeDrop && !TryFindRoomAtRoadHeight(ref roadPosition, uprightRotation))
            {
                nextReattachAttemptTime = Time.time + VehicleReattachRetryInterval;
                return;
            }

            int node = network.FindNodeAhead(roadPosition, uprightRotation * Vector3.forward);
            if (node < 0)
            {
                reattachAttempts++;
                if (reattachAttempts >= VehicleReattachMaxAttempts)
                {
                    enabled = false;
                    return;
                }
                nextReattachAttemptTime = Time.time + VehicleReattachRetryInterval;
                return;
            }

            targetNode = node;
            fromNode = -1;
            network.LaneOccupancy?.Enter(this, fromNode, targetNode);
            RecoveringCars.Remove(this);

            // Carry on from the car's actual forward motion instead of snapping it to a halt (or to
            // its pre-impact speed): Driving imposes this speed from the next tick on and ramps it
            // with the usual acceleration/braking. A car sliding backwards starts from rest.
            Vector3 flatVelocity = rb.linearVelocity;
            flatVelocity.y = 0f;
            speed = Mathf.Clamp(Vector3.Dot(flatVelocity, uprightRotation * Vector3.forward), 0f, maxSpeed);

            // Back to road height on the Rigidbody, the transform and the velocity together, so
            // neither the next physics step nor interpolation leaves anything floating. A car
            // resting on the sidewalk (0.18m up) is pulled down into its slab too and drives off
            // it partly sunk -- better than keeping that height on the road for good.
            transform.SetPositionAndRotation(roadPosition, uprightRotation);
            rb.position = roadPosition;
            rb.rotation = uprightRotation;
            rb.linearVelocity = flatVelocity;

            physicsState = PhysicsState.Driving;
            EnterDrivingPhysics();
        }

        /// <summary>
        /// Height of the road surface of this car's own city: every TrafficNetwork node is built at
        /// local y = 0 and projected through the network's transform (SPEC 16), so this is 0 for a
        /// city at the origin and follows a city copied to another height.
        /// </summary>
        private float RoadHeight => network != null ? network.transform.position.y : 0f;

        /// <summary>
        /// Whether this car's own box fits at <paramref name="position"/> (on the road) with
        /// nothing but itself in it. The box starts VehicleRoomCheckFloorClearance above the road,
        /// so the road, sidewalk and kerb under it never count, and is shrunk by a few centimetres
        /// on each side so a body merely touching it doesn't either. Anything else that isn't a
        /// trigger blocks: another car, the player's car, a pedestrian, a prop.
        /// </summary>
        private bool HasRoomAtRoadHeight(Vector3 position, Quaternion rotation)
        {
            if (!TryGetOwnBox(position, rotation, out Vector3 center, out Vector3 halfExtents, out Quaternion boxRotation))
                return true;

            int count = Physics.OverlapBoxNonAlloc(center, halfExtents, overlaps, boxRotation, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider hit = overlaps[i];
                if (hit == ownCollider || (hit.attachedRigidbody != null && hit.attachedRigidbody == rb))
                    continue;
                return false;
            }
            return true;
        }

        /// <summary>
        /// The first spot along the car's heading, at road height, where HasRoomAtRoadHeight finds
        /// room: <paramref name="roadPosition"/> itself, then VehicleReattachSpotSteps car lengths
        /// (plus VehicleReattachSpotGap) behind and ahead of it. A car knocked onto the roof of a
        /// car that keeps driving rides along with it, so the road right under it is never free;
        /// one length back is usually already clear of the car carrying it. On success
        /// <paramref name="roadPosition"/> is moved there. FindNodeAhead then attaches the car from
        /// that spot like from any other.
        /// </summary>
        private bool TryFindRoomAtRoadHeight(ref Vector3 roadPosition, Quaternion rotation)
        {
            Vector3 forward = rotation * Vector3.forward;
            float step = OwnLength() + VehicleReattachSpotGap;
            foreach (int steps in VehicleReattachSpotSteps)
            {
                Vector3 spot = roadPosition + forward * (steps * step);
                if (!HasRoomAtRoadHeight(spot, rotation))
                    continue;
                roadPosition = spot;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Whether this car's box, where it is now, overlaps another enabled CarAgent's collider
        /// (resolved through ColliderRegistry, like the forward sensor, so nothing else counts:
        /// not the road, not a prop, not a pedestrian). Used before a kinematic car goes back to
        /// dynamic; see SetPhysicsSimulated.
        /// </summary>
        private bool OverlapsAnotherCar()
        {
            if (!TryGetOwnBox(rb.position, rb.rotation, out Vector3 center, out Vector3 halfExtents, out Quaternion boxRotation))
                return false;

            int count = Physics.OverlapBoxNonAlloc(center, halfExtents, overlaps, boxRotation, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                if (ColliderRegistry.TryGetValue(overlaps[i].GetEntityId(), out CarAgent other) && other != this)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// This car's own collider as a box placed at <paramref name="position"/> with
        /// <paramref name="rotation"/>, for the overlap checks above: it starts
        /// VehicleRoomCheckFloorClearance above <paramref name="position"/>'s height, so the road,
        /// sidewalk and kerb under the car never count, and is shrunk by a few centimetres on each
        /// side so a body merely touching it doesn't either. False without a collider (or with one
        /// too flat to leave anything above the clearance).
        /// </summary>
        private bool TryGetOwnBox(Vector3 position, Quaternion rotation, out Vector3 center, out Vector3 halfExtents, out Quaternion boxRotation)
        {
            const float skin = 0.05f;
            boxRotation = rotation;
            if (ownCollider is BoxCollider box)
            {
                Vector3 scale = transform.lossyScale;
                Vector3 absScale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
                center = position + rotation * Vector3.Scale(box.center, scale);
                halfExtents = Vector3.Scale(box.size * 0.5f, absScale);
            }
            else if (ownCollider != null)
            {
                Bounds bounds = ownCollider.bounds;
                center = position + (bounds.center - transform.position);
                halfExtents = bounds.extents;
                boxRotation = Quaternion.identity; // world-aligned bounds
            }
            else
            {
                center = position;
                halfExtents = Vector3.zero;
                return false;
            }

            float top = center.y + halfExtents.y;
            float bottom = Mathf.Max(center.y - halfExtents.y, position.y + VehicleRoomCheckFloorClearance);
            if (top <= bottom)
                return false;

            center.y = (top + bottom) * 0.5f;
            halfExtents.y = (top - bottom) * 0.5f;
            halfExtents.x = Mathf.Max(0.01f, halfExtents.x - skin);
            halfExtents.z = Mathf.Max(0.01f, halfExtents.z - skin);
            return true;
        }

        /// <summary>Length of this car along its heading: its BoxCollider's, else its collider's widest horizontal extent.</summary>
        private float OwnLength()
        {
            if (ownCollider is BoxCollider box)
                return box.size.z * Mathf.Abs(transform.lossyScale.z);
            if (ownCollider != null)
            {
                Vector3 size = ownCollider.bounds.size;
                return Mathf.Max(size.x, size.z);
            }
            return 0f;
        }

        /// <summary>
        /// Clear distance to the stop line of the crossing the vehicle is approaching:
        /// infinite if it has right of way, and the remaining distance to the line if it doesn't.
        /// Once past the line the vehicle keeps going, so it never stops inside the crossing.
        /// </summary>
        private float IntersectionClearance(TrafficNetwork.Node node, float distance)
        {
            float toStopLine = distance - network.StopLineBack;
            if (toStopLine < -0.5f)
            {
                return float.MaxValue;
            }

            bool mustStop;
            TrafficLightState? state = network.LightState(targetNode);
            if (state.HasValue)
            {
                // On amber only a car that still has enough room to brake comfortably stops.
                mustStop = state.Value == TrafficLightState.Red
                           || (state.Value == TrafficLightState.Amber && toStopLine > 5f);
                if (mustStop)
                {
                    stopReason = StopReason.TrafficLight;
                }
            }
            else if (toStopLine < yieldDistance)
            {
                // Unsignalled crossing: slows down like at a give-way sign, and priority is only
                // claimed right at the stop line, once the vehicle can cross immediately.
                // Claiming it from further away held it unused and blocked everyone else.
                approachingUnsignalled = true;
                mustStop = toStopLine < claimDistance && !network.TryReserve(node.Intersection, carId);
                if (mustStop)
                {
                    stopReason = StopReason.Priority;
                }
                else if (toStopLine < claimDistance)
                {
                    reservedIntersection = node.Intersection;
                }
            }
            else
            {
                mustStop = false;
            }

            return mustStop ? toStopLine : float.MaxValue;
        }

        /// <summary>
        /// Clear distance to the car ahead, minus the minimum gap. Tries
        /// <see cref="TrafficNetwork.LaneOccupancy"/> first for the common "another car ahead on
        /// this same lane segment" case (item 8, stage 3) -- cheap, no physics query -- and only
        /// falls back to the SphereCast sensor below when it has no answer (empty/absent segment,
        /// a car about to turn, or genuine cross-traffic at a crossing, none of which the index
        /// attempts to resolve). The two opposing-traffic deadlock rules below only ever fire from
        /// the SphereCast path: cars sharing one directed lane segment share the same heading by
        /// construction, so they can never be "head-on" to each other.
        /// </summary>
        private float VehicleAheadClearance()
        {
            // The direction actually used to decide "ahead" everywhere below, in place of
            // transform.forward: mid-corner, RotateTowards keeps this car's heading lagging behind
            // its actual path for the whole turn, so two cars rounding the same corner a few metres
            // apart can have noticeably different transform.forward -- enough that a projection
            // using either car's live heading puts the other one "behind" it, even head-on into its
            // rear bumper. The vector to this car's own target node follows the path, not the lag,
            // so it stays reliable through the turn.
            Vector3 towardTarget = DirectionToTarget();

            if (network.LaneOccupancy != null && network.LaneOccupancy.TryGetCarAhead(this, fromNode, targetNode, towardTarget, out CarAgent laneAhead))
            {
                // Measured the same way the SphereCast below measures it -- from the sensor
                // origin (2.2m ahead of this car's centre) to the other car's actual collider
                // surface -- not centre-to-centre. Centre-to-centre ignored both cars' own length,
                // so a queue converging on the same lane segment settled with `minGap` between
                // centres while their (2.5-3m long) bodies still overlapped by a couple of metres:
                // a real pile-up, not just a visual one. Falls back to centre-to-centre only if the
                // other car has no collider yet (shouldn't happen for a generated vehicle, but the
                // proxy collider is assigned by the generator, not guaranteed by this component).
                Vector3 laneOrigin = transform.position + Vector3.up * 0.9f + towardTarget * 2.2f;
                float laneDistance = laneAhead.OwnCollider != null
                    ? Vector3.Distance(laneOrigin, laneAhead.OwnCollider.ClosestPoint(laneOrigin))
                    : Vector3.Distance(transform.position, laneAhead.transform.position);
                return laneDistance <= 0.001f ? 0f : laneDistance - minGap;
            }

            // SPEC 20 (b): mid-block, with nobody ahead on its own segment, the physics fallback
            // below has nothing left to find -- see CanSkipVehicleOverlap.
            if (VehicleSensorShortcut && CanSkipVehicleOverlap(towardTarget))
            {
                if (VerifyVehicleShortcut)
                    RecordShortcutMiss(towardTarget);
                return float.MaxValue;
            }

            // OverlapSphere centred on this car's own position, not on a point offset ahead of it --
            // a SphereCast (or an OverlapSphere at that offset point) has a blind spot for any
            // vehicle whose body spans past the offset point without its surface actually touching
            // the small sensor sphere there, which a long vehicle (a Truck/Garbage-Truck a couple
            // of metres ahead) triggers easily: the cast/overlap finds nothing, this car never
            // brakes, and it drives straight into it. Scanning from the car's own centre out to the
            // full sensorRange has no such gap; forward/lateral projection below re-applies the same
            // narrow forward cone a directional cast gave for free, so a car in an adjacent lane
            // still isn't mistaken for one ahead in this one.
            using var _ = TrafficManager.VehicleOverlapMarker.Auto();
            Vector3 egoPosition = transform.position;
            Vector3 origin = egoPosition + Vector3.up * 0.9f + towardTarget * 2.2f;
            int count = Physics.OverlapSphereNonAlloc(egoPosition + Vector3.up * 0.9f, sensorRange, overlaps,
                vehicleMask, QueryTriggerInteraction.Ignore);

            if (count == overlaps.Length)
            {
                Debug.LogWarning($"{name}: forward sensor hit its {overlaps.Length}-collider limit; the closest vehicle may be missing from this frame's results.", this);
            }

            float clearance = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                Collider collider = overlaps[i];
                Vector3 offset = collider.transform.position - egoPosition;
                float along = Vector3.Dot(offset, towardTarget);
                if (along <= 0f)
                {
                    continue;
                }

                Vector3 lateral = offset - along * towardTarget;
                if (lateral.sqrMagnitude > sensorRadius * sensorRadius)
                {
                    continue;
                }

                float distance = Vector3.Distance(origin, collider.ClosestPoint(origin));
                clearance = ProcessVehicleCollider(collider, distance, clearance);
            }

            return clearance;
        }

        /// <summary>
        /// SPEC 20 (b): true when the OverlapSphere fallback of <see cref="VehicleAheadClearance"/>
        /// cannot find a car the lane index has not already ruled out. Called only after
        /// TrafficLaneOccupancy found no car ahead on this car's own segment. It requires:
        /// - a proper segment (fromNode known): a freshly spawned or re-attached car registers as
        ///   (-1, target) and does not know which physical segment it shares;
        /// - this car farther than sensorRange + MidBlockMargin from its target node, so neither
        ///   the crossing nor the next segment is within reach;
        /// - no other car heading to the same target node ahead of it, under any key: one physical
        ///   lane holds cars registered under different from-nodes (straight through a crossing as
        ///   (previous entry, next entry), after a turn as (exit, next entry), spawned or re-attached
        ///   as (-1, target)), and the lane index above only looked at this car's own key. Found by
        ///   the exact verification test (SPEC 20, step 1b);
        /// - this car farther than CrossingClearDistance from the centre of the crossing it has just
        ///   left (fromNode's): until then a car still crossing it -- turning across this car's
        ///   path, or merging into its lane before reaching the node where it would switch segment
        ///   -- can be right ahead of it while the lane index has it on another segment. Found by
        ///   the exact verification test (SPEC 20, step 1b);
        /// - no car in Recovering within reach (it left the index without being disabled).
        /// Opposite-lane traffic was never "ahead" (lateral filter), and a disabled car is out of
        /// ColliderRegistry, so the fallback ignored it too.
        /// </summary>
        private bool CanSkipVehicleOverlap(Vector3 towardTarget)
        {
            if (fromNode < 0 || targetNode < 0 || network.LaneOccupancy == null)
                return false;

            float reach = sensorRange + MidBlockMargin;
            Vector3 toTarget = network.GetNode(targetNode).Position - transform.position;
            toTarget.y = 0f;
            if (toTarget.sqrMagnitude <= reach * reach)
                return false;

            if (network.LaneOccupancy.HasCarAheadHeadingTo(this, targetNode, towardTarget))
                return false;

            Vector3 fromCrossing = transform.position - network.IntersectionCentre(network.GetNode(fromNode).Intersection);
            fromCrossing.y = 0f;
            if (fromCrossing.sqrMagnitude <= CrossingClearDistance * CrossingClearDistance)
                return false;

            Vector3 egoPosition = transform.position;
            for (int i = 0; i < RecoveringCars.Count; i++)
            {
                CarAgent other = RecoveringCars[i];
                if (other != null && other != this && (other.transform.position - egoPosition).sqrMagnitude <= reach * reach)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// SPEC 20 (b), tests only: runs the OverlapSphere scan the shortcut skipped, without
        /// ProcessVehicleCollider's deadlock side effects, and records the closest car it would
        /// have braked for (within brakeDistance of clearance), with both cars' graph state.
        /// </summary>
        private void RecordShortcutMiss(Vector3 towardTarget)
        {
            Vector3 egoPosition = transform.position;
            Vector3 origin = egoPosition + Vector3.up * 0.9f + towardTarget * 2.2f;
            var hits = new Collider[32];
            int count = Physics.OverlapSphereNonAlloc(egoPosition + Vector3.up * 0.9f, sensorRange, hits,
                vehicleMask, QueryTriggerInteraction.Ignore);

            CarAgent blocker = null;
            float best = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                Collider collider = hits[i];
                if (!ColliderRegistry.TryGetValue(collider.GetEntityId(), out CarAgent other) || other == this)
                    continue;

                Vector3 offset = collider.transform.position - egoPosition;
                float along = Vector3.Dot(offset, towardTarget);
                if (along <= 0f)
                    continue;
                Vector3 lateral = offset - along * towardTarget;
                if (lateral.sqrMagnitude > sensorRadius * sensorRadius)
                    continue;

                float distance = Vector3.Distance(origin, collider.ClosestPoint(origin));
                float gap = distance <= 0.001f ? 0f : distance - minGap;
                if (gap < best)
                {
                    best = gap;
                    blocker = other;
                }
            }

            if (blocker == null || best >= brakeDistance || ShortcutMisses.Count >= 500)
                return;

            Vector3 toTarget = network.GetNode(targetNode).Position - egoPosition;
            Vector3 fromFrom = egoPosition - network.GetNode(fromNode).Position;
            toTarget.y = 0f;
            fromFrom.y = 0f;
            ShortcutMisses.Add(
                $"self(from={fromNode}, to={targetNode}, toTarget={toTarget.magnitude:0.0}, fromFrom={fromFrom.magnitude:0.0}, speed={speed:0.0}) " +
                $"blocker(from={blocker.fromNode}, to={blocker.targetNode}, state={blocker.physicsState}, enabled={blocker.enabled}, speed={blocker.speed:0.0}, " +
                $"sameKey={(blocker.fromNode == fromNode && blocker.targetNode == targetNode)}, toMyFrom={blocker.targetNode == fromNode}, toMyTarget={blocker.targetNode == targetNode}) gap={best:0.0}");
        }

        /// <summary>
        /// Shared by the SphereCast sweep and its OverlapSphere fallback in
        /// <see cref="VehicleAheadClearance"/>: resolves a hit collider to the other <see cref="CarAgent"/>,
        /// applies the head-on deadlock rule, and folds its gap into <paramref name="clearance"/>.
        /// </summary>
        private float ProcessVehicleCollider(Collider collider, float distance, float clearance)
        {
            // Discarded by identity, never by distance: a zero-distance hit is
            // the car's own collider, but also the car already bumper-to-bumper ahead, and
            // filtering by distance made it invisible and drove into it. A hit collider that
            // isn't in ColliderRegistry at all (rather than resolving to `this`) can no longer
            // be a car with its collider buried in a child, out of the sensor's layer mask —
            // CityGeneratorColliderUtility guarantees every generated vehicle has a root-level,
            // correctly-layered collider; an unregistered hit here is unrelated scene geometry.
            if (!ColliderRegistry.TryGetValue(collider.GetEntityId(), out CarAgent other) || other == this)
            {
                return clearance;
            }

            // Only head-on obstacles can deadlock: regular traffic never produces one
            // (opposing lanes are separated by laneOffset), so this cannot fire on a queue.
            if (Vector3.Dot(transform.forward, other.transform.forward) < -0.3f)
            {
                if (IsDeadlockedWith(other))
                {
                    breakingDeadlockUntil = Time.time + deadlockBreakDuration;
                }

                if (Time.time < breakingDeadlockUntil)
                {
                    return clearance;
                }
            }

            float gap = distance <= 0.001f ? 0f : distance - minGap;
            return Mathf.Min(clearance, gap);
        }

        /// <summary>
        /// Flat direction from this car to its target node, falling back to its own forward when
        /// it is standing on the node. See VehicleAheadClearance for why this, rather than
        /// transform.forward, is what "ahead" means for the sensors.
        /// </summary>
        private Vector3 DirectionToTarget()
        {
            TrafficNetwork.Node targetNodeInfo = network.GetNode(targetNode);
            Vector3 towardTarget = targetNodeInfo.Position - transform.position;
            towardTarget.y = 0f;
            return towardTarget.sqrMagnitude > 0.0001f ? towardTarget.normalized : transform.forward;
        }

        /// <summary>
        /// SPEC 19: clear distance to the nearest <see cref="TrafficObstacle"/> in this car's path,
        /// minus the minimum gap -- the same meaning as the vehicle and pedestrian sensors, so an
        /// obstacle is braked for exactly like a car ahead. Free (an empty-list check) when no
        /// TrafficObstacle is enabled, which keeps a scene without one identical to before.
        ///
        /// Tests each registered collider on its own with Collider.Raycast instead of a scene
        /// query: that ignores layers by construction (the user's car lives on whatever layer its
        /// own game needs) and never shares a hit buffer with the rest of the scene. Three parallel
        /// rays -- centre and both sides of the car -- catch an obstacle that only partly blocks
        /// the lane, and the rays run at a height inside the vertical overlap between this car's
        /// body and the obstacle, so a low obstacle isn't missed by a fixed-height ray.
        /// </summary>
        private float ObstacleAheadClearance()
        {
            IReadOnlyList<Collider> obstacles = TrafficObstacle.RegisteredColliders;
            if (obstacles.Count == 0)
                return float.MaxValue;

            Vector3 egoPosition = transform.position;
            Vector3 towardTarget = DirectionToTarget();
            Vector3 side = Vector3.Cross(Vector3.up, towardTarget);
            float reach = SensorOriginOffset + sensorRange;

            float bodyBottom = egoPosition.y;
            float bodyTop = egoPosition.y + 2f;
            if (ownCollider != null)
            {
                Bounds ownBounds = ownCollider.bounds;
                bodyBottom = ownBounds.min.y;
                bodyTop = ownBounds.max.y;
            }

            float clearance = float.MaxValue;
            for (int i = 0; i < obstacles.Count; i++)
            {
                Collider obstacle = obstacles[i];
                if (obstacle == null || !obstacle.enabled || !obstacle.gameObject.activeInHierarchy)
                    continue;

                // Never this car itself, should someone put a TrafficObstacle on a generated vehicle.
                if (obstacle.transform.IsChildOf(transform))
                    continue;

                Bounds bounds = obstacle.bounds;
                if (bounds.SqrDistance(egoPosition) > reach * reach)
                    continue;

                float low = Mathf.Max(bounds.min.y, bodyBottom);
                float high = Mathf.Min(bounds.max.y, bodyTop);
                if (high <= low)
                    continue;

                float rayY = high - low > 0.1f
                    ? Mathf.Clamp(egoPosition.y + SensorHeight, low + 0.05f, high - 0.05f)
                    : (low + high) * 0.5f;
                Vector3 centre = new Vector3(egoPosition.x, rayY, egoPosition.z);

                for (int lane = -1; lane <= 1; lane++)
                {
                    var ray = new Ray(centre + side * (lane * sensorHalfWidth), towardTarget);
                    if (!obstacle.Raycast(ray, out RaycastHit hit, reach))
                        continue;

                    // Measured from the shared sensor origin, not the car's centre.
                    float distance = Mathf.Max(0f, hit.distance - SensorOriginOffset);
                    float gap = distance <= 0.001f ? 0f : distance - minGap;
                    clearance = Mathf.Min(clearance, gap);
                }
            }

            return clearance;
        }

        /// <summary>
        /// Clear distance to the nearest detected pedestrian, minus the minimum gap. Independent
        /// of vehicleMask/VehicleAheadClearance: pedestrian and player colliders sit on their own
        /// Pedestrian layer (see pedestrianMask), and QueryTriggerInteraction.Collide is set
        /// explicitly here rather than relying on the project's global trigger-query setting —
        /// harmless for pedestrians/the player, whose colliders are solid, not triggers.
        /// </summary>
        private float PedestrianAheadClearance()
        {
            if (pedestrianRoadProximity == null && Time.time >= nextProximityLookupTime)
            {
                pedestrianRoadProximity = FindAnyObjectByType<PedestrianRoadProximityGrid>();
                nextProximityLookupTime = Time.time + ProximityLookupRetryInterval;
            }

            // Item 8, stage 4: once the pedestrian count justifies it, query the shared proximity
            // grid instead of casting -- falls back to the SphereCast below whenever the grid
            // doesn't exist (no PedestrianManager in the scene, e.g. Include Pedestrians off) or
            // hasn't reported enough agents yet.
            if (pedestrianRoadProximity != null && pedestrianRoadProximity.HasEnoughAgents)
                return PedestrianAheadClearanceFromGrid();

            Vector3 origin = transform.position + Vector3.up * 0.9f + transform.forward * 2.2f;
            int count = Physics.SphereCastNonAlloc(origin, sensorRadius, transform.forward, pedestrianHits,
                sensorRange, pedestrianMask, QueryTriggerInteraction.Collide);

            if (count == pedestrianHits.Length)
            {
                Debug.LogWarning($"{name}: pedestrian sensor hit its {pedestrianHits.Length}-collider limit; the closest pedestrian may be missing from this frame's results.", this);
            }

            float clearance = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                float gap = pedestrianHits[i].distance <= 0.001f ? 0f : pedestrianHits[i].distance - minGap;
                clearance = Mathf.Min(clearance, gap);
            }

            // See the `overlaps` field comment on VehicleAheadClearance: catches a pedestrian (or
            // the player, on the same layer) already flush against the sensor origin, which the
            // sweep above silently misses.
            if (Physics.OverlapSphereNonAlloc(origin, sensorRadius, pedestrianOverlaps, pedestrianMask,
                    QueryTriggerInteraction.Collide) > 0)
            {
                clearance = 0f;
            }

            return clearance;
        }

        /// <summary>
        /// Same intent as the SphereCast fallback above, answered from
        /// <see cref="PedestrianRoadProximityGrid"/> instead: only pedestrians roughly ahead (a
        /// forward-dot check, mirroring the cast's cone) within sensorRange count. The player is on
        /// the same Pedestrian layer as every NPC and the SphereCast sensor always detected it, but
        /// the player is never itself a PedestrianAgent, so it can never be one of the grid's own
        /// bucketed entries -- checked separately via TryGetPlayerPosition instead.
        /// </summary>
        private float PedestrianAheadClearanceFromGrid()
        {
            Vector3 origin = transform.position + Vector3.up * 0.9f + transform.forward * 2.2f;
            if (PedestrianSensorShortcut)
            {
                // SPEC 20 (c): only the cells the sensor's own corridor touches -- from the car's
                // centre (a pedestrian at the bumper still counts, see below) to the end of its
                // range, widened by the lateral cutoff -- instead of the whole square around origin.
                Vector3 corridorEnd = origin + transform.forward * sensorRange;
                Vector3 centre = transform.position;
                var widen = new Vector3(PedestrianLateralCutoff, 0f, PedestrianLateralCutoff);
                pedestrianRoadProximity.QueryBox(Vector3.Min(centre, corridorEnd) - widen,
                    Vector3.Max(centre, corridorEnd) + widen, pedestrianQueryResults);
            }
            else
            {
                pedestrianRoadProximity.QueryNear(origin, sensorRange, pedestrianQueryResults);
            }

            // The "ahead" cone is measured from this car's own centre, not from `origin`: origin
            // already sits 2.2m ahead of centre, so a pedestrian closer than that to the car (the
            // exact "standing right at the bumper" case) projects *behind* origin along forward,
            // scoring a negative dot and getting filtered out as "not ahead" -- never detected, no
            // matter how close. Distance/gap still uses `origin`, matching the SphereCast fallback's
            // calibration of minGap.
            Vector3 carPosition = transform.position;
            float clearance = float.MaxValue;
            for (int i = 0; i < pedestrianQueryResults.Count; i++)
            {
                if (!IsPedestrianInPath(pedestrianQueryResults[i].transform.position, carPosition, out float distance))
                    continue;

                float gap = distance <= 0.001f ? 0f : distance - minGap;
                clearance = Mathf.Min(clearance, gap);
            }

            if (pedestrianRoadProximity.TryGetPlayerPosition(out Vector3 playerPosition)
                && IsPedestrianInPath(playerPosition, carPosition, out float playerDistance))
            {
                float gap = playerDistance <= 0.001f ? 0f : playerDistance - minGap;
                clearance = Mathf.Min(clearance, gap);
            }

            return clearance;

            bool IsPedestrianInPath(Vector3 pedestrianPosition, Vector3 egoPosition, out float distanceFromOrigin)
            {
                distanceFromOrigin = 0f;
                Vector3 fromCar = pedestrianPosition - egoPosition;
                if (fromCar.sqrMagnitude > 0.001f)
                {
                    // Lateral cutoff on top of the forward cone: without it, a pedestrian standing
                    // still on the sidewalk kerb -- never stepping onto the road -- reads as "ahead"
                    // for several metres of approach (a wide cone reaches far to the side at range)
                    // and the car brakes hard for someone who was never in its way. PedestrianNetwork
                    // places a kerb roughly one lane-width-and-a-bit out from this car's own lane
                    // centre; 1.6m keeps a pedestrian already in or stepping into this lane covered
                    // while excluding one still waiting at the kerb.
                    Vector3 direction = fromCar.normalized;
                    if (Vector3.Dot(direction, transform.forward) < 0.5f)
                        return false;

                    Vector3 lateral = fromCar - Vector3.Dot(fromCar, transform.forward) * transform.forward;
                    if (lateral.sqrMagnitude > PedestrianLateralCutoff * PedestrianLateralCutoff)
                        return false;
                }

                distanceFromOrigin = Vector3.Distance(pedestrianPosition, origin);
                return distanceFromOrigin <= sensorRange;
            }
        }

        /// <summary>
        /// Whether this car and a head-on obstacle are in a mutual deadlock. Two cars whose paths
        /// cross inside a crossing can end up nose to nose, each one seeing the other and setting
        /// its own speed to zero: that state is absorbing, nothing else in the logic undoes it,
        /// and the queues behind them grow until the whole city stops.
        ///
        /// The lower <see cref="CarId"/> pulls away first so only one of the pair moves; if that
        /// one is itself blocked and the jam outlives three timeouts, the tie-break is dropped so
        /// the deadlock always resolves.
        /// </summary>
        private bool IsDeadlockedWith(CarAgent other)
        {
            if (stoppedTime < deadlockTimeout || lastStopReason != StopReason.VehicleAhead)
            {
                return false;
            }

            return carId < other.CarId || stoppedTime > deadlockTimeout * 3f;
        }

        /// <summary>
        /// Releases priority if the vehicle holding it has stopped for another reason
        /// and hasn't entered the crossing yet: holding it while waiting for another car is what
        /// caused the mutual deadlock. If it's already inside the crossing it keeps it until leaving.
        /// </summary>
        private void ReleaseReservationWhileBlocked()
        {
            if (reservedIntersection < 0 || speed > 0.5f || stopReason != StopReason.VehicleAhead)
            {
                return;
            }

            Vector3 centre = network.IntersectionCentre(reservedIntersection);
            if (Vector3.Distance(transform.position, centre) > 7f)
            {
                network.Release(reservedIntersection, carId);
                reservedIntersection = -1;
            }
        }

        /// <summary>Releases a crossing's priority as soon as the vehicle has moved away from it.</summary>
        private void ReleaseStaleReservation(TrafficNetwork.Node node)
        {
            if (reservedIntersection < 0 || reservedIntersection == node.Intersection)
            {
                return;
            }

            Vector3 centre = network.IntersectionCentre(reservedIntersection);
            if (Vector3.Distance(transform.position, centre) > 10f)
            {
                network.Release(reservedIntersection, carId);
                reservedIntersection = -1;
            }
        }

        private void AdvanceToNextNode()
        {
            int next = network.PickNextNode(targetNode);
            if (next < 0)
            {
                // A genuine dead end: on a full rectangular grid this never happens (every
                // reachable node has a further exit), but a Custom Grid shape can legitimately
                // end a street at its own boundary. CarAgent has no route planning or reversing,
                // so there's nowhere safe to send it -- disable rather than fall back to a blind
                // "nearest node ahead" search across the whole network, which used to latch onto
                // an unrelated, disconnected canvas node possibly far outside the built shape and
                // drive the vehicle off-road into empty space to reach it.
                enabled = false;
                return;
            }

            network.LaneOccupancy?.Leave(this, fromNode, targetNode);
            fromNode = targetNode;
            targetNode = next;
            network.LaneOccupancy?.Enter(this, fromNode, targetNode);
        }

        private void OnDrawGizmosSelected()
        {
            if (network == null || targetNode < 0)
            {
                return;
            }

            TrafficNetwork.Node node = network.GetNode(targetNode);
            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(transform.position + Vector3.up, node.Position + Vector3.up);
            Gizmos.DrawWireSphere(node.Position + Vector3.up * 0.3f, 0.6f);

            if (node.IsEntry)
            {
                Gizmos.color = Color.red;
                Vector3 stop = network.StopLinePosition(targetNode);
                Gizmos.DrawLine(stop + Vector3.up * 0.1f, stop + Vector3.up * 1.5f);
            }
        }
    }
}
