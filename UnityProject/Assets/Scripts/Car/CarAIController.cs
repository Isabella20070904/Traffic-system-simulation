using System.Collections.Generic;
using UnityEngine;

// Minimal-rebuild AI driver.
// The original controller steered straight at a waypoint only 3-4 m ahead and switched waypoints
// when it got within 3 m; on this grid's tight 6 m corners cars overshot, circled the missed
// waypoint or stalled behind each other. This version keeps the legacy public API used by
// CarWalkPath, but replaces the control core with:
//   * pure-pursuit steering toward a look-ahead point on the centre line (arc-length sampled),
//   * curvature-based speed limit (slows down for the intersections),
//   * simple distance-based car following (no deadlock when the lead car resumes),
//   * WheelCollider torque/brake control instead of CarMove's input clamp,
//   * stuck / off-road / flipped recovery as a safety net.
[RequireComponent(typeof(CarMove))]
public class CarAIController : MonoBehaviour
{
    public bool manipulate;
    public bool tempStop;

    // ------------------------------------------------------------------ legacy API (CarWalkPath)
    public float MOVE_SPEED { get { return moveSpeed; } set { moveSpeed = value; } }
    public float INCREASE { get { return speedIncrease; } set { speedIncrease = value; } }
    public float DECREASE { get { return speedDecrease; } set { speedDecrease = value; } }
    public float START_SPEED { get { return startSpeed; } private set { } }
    public float TO_CAR { get { return distanceToCar; } set { distanceToCar = value; } }
    public float TO_SEMAPHORE { get { return distanceToSemaphore; } set { distanceToSemaphore = value; } }
    public float MaxAngle { get { return maxAngleToMoveBreak; } set { maxAngleToMoveBreak = value; } }
    public bool INSIDE { get { return insideSemaphore; } set { insideSemaphore = value; } }
    public bool TEMP_STOP { get { return tempStop; } private set { } }

    // ------------------------------------------------------------------ diagnostics
    public float CurrentSpeedMps { get { return forwardSpeed; } }
    public float LateralError { get { return lateralError; } }
    public float SteerDegrees { get { return steerAngle; } }
    public float ProgressMetres { get { return progress; } }
    public float LoopLength { get { return loopLength; } }
    public int CompletedLaps { get { return loopLength > 0.1f ? Mathf.Max(0, Mathf.FloorToInt(progress / loopLength)) : 0; } }
    public bool IsReversing { get { return reverseTimer > 0f; } }
    public bool StoppedBySignal { get; private set; }
    public float DistanceToStopLine { get; private set; }

    // ------------------------------------------------------------------ tuning constants
    private const float LookAheadDistance = 7.0f; // look-ahead at cruise speed (measured stable setting)
    private const float LookAheadMin = 5.0f;      // look-ahead in corners: shortens pure-pursuit corner cutting
    private const float LookAheadTime = 0.9f;     // look-ahead = speed * 0.9 s + 1.0 m, clamped to [5, 7]
    private const float CornerSpeed = 3.6f;
    private const float CruiseSpeedCap = 6.8f;
    private const float MaxSteerDegrees = 30f;
    private const float SteerSmoothRate = 140f;   // deg / s
    private const float AccelMax = 2.2f;          // m/s^2
    private const float BrakeMax = 5.5f;          // m/s^2
    private const float FollowGap = 4.0f;         // bumper-to-bumper standstill gap
    private const float TimeHeadway = 0.8f;       // extra gap (s) per m/s of own speed
    private const float ObstacleHorizon = 18f;
    private const float PathFollowHorizon = 26f;  // 1D path-distance horizon for car following
    private const float MinBumperGap = 0.6f;      // hard minimum bumper gap kept by the safety speed limit
    private const float FollowSafetyDecel = 4.0f; // decel available for the hard minimum-gap limit

    // Every AI car registers here; all of them drive the same loop, so their order along the path
    // (arc-length s) gives an exact bumper-to-bumper gap that does not depend on raycasts.
    private static readonly List<CarAIController> ActiveCars = new List<CarAIController>();

    // ------------------------------------------------------------------ state
    private Rigidbody rigbody;
    private BoxCollider bc;
    private MovePath movePath;
    private WheelCollider[] wheels;
    private readonly List<WheelCollider> frontWheels = new List<WheelCollider>();

    private float moveSpeed = 8f;
    private float startSpeed;
    private float speedIncrease = 2f;
    private float speedDecrease = 2f;
    private float distanceToCar = 10f;
    private float distanceToSemaphore = 10f;
    private float maxAngleToMoveBreak = 8f;
    private bool insideSemaphore;

    private float wheelbase = 2.2f;
    private float wheelRadius = 0.5f;
    private float forwardSpeed;
    private float steerAngle;
    private float lateralError;
    private float progress;
    private float lastS;
    private float stuckTimer;
    private float reverseTimer;
    private float offRoadTimer;

    private Vector3[] loopPoints;
    private float[] cumDist;
    private int pointCount;
    private float loopLength;
    private int nearestSegment = -1;
    private bool pathReady;
    private WalkPath loopPath;
    private readonly List<TrafficSignalController> pathSignals = new List<TrafficSignalController>();
    private readonly List<float> pathSignalS = new List<float>();
    private readonly List<bool> pathSignalDecided = new List<bool>();
    private readonly List<bool> pathSignalGo = new List<bool>();

    public float PathS { get { return lastS; } }
    public float HalfLength { get { return bc != null ? bc.size.z * 0.5f : 1.85f; } }
    public string LoopName { get { return loopPath != null ? loopPath.name : "?"; } }

    private void Awake()
    {
        rigbody = GetComponent<Rigidbody>();
        movePath = GetComponent<MovePath>();
        CarWheels cw = GetComponent<CarWheels>();
        if (cw != null && cw.WheelColliders != null) wheels = cw.WheelColliders;
    }

    private void Start()
    {
        // Cars are on layer 8; traffic interaction is handled by ScanAhead so vehicles never
        // bounce off each other physically (prevents pile-up launches on tight corners).
        Physics.IgnoreLayerCollision(8, 8, true);
        manipulate = false;
        if (moveSpeed <= 0.01f) moveSpeed = 8f;
        if (distanceToCar <= 0.01f) distanceToCar = 10f;
        startSpeed = moveSpeed;

        bc = GetComponent<BoxCollider>();
        if (bc == null)
        {
            BoxCollider[] boxes = GetComponentsInChildren<BoxCollider>();
            if (boxes.Length > 0) bc = boxes[0];
        }

        if (wheels != null && wheels.Length > 0)
        {
            float frontZ = 0f, rearZ = 0f; int frontCount = 0, rearCount = 0;
            float radiusSum = 0f;
            foreach (WheelCollider w in wheels)
            {
                radiusSum += w.radius;
                if (w.transform.localPosition.z > 0.01f)
                {
                    frontWheels.Add(w);
                    frontZ += w.transform.localPosition.z;
                    frontCount++;
                }
                else
                {
                    rearZ += w.transform.localPosition.z;
                    rearCount++;
                }
                WheelFrictionCurve ff = w.forwardFriction;
                ff.stiffness = 1.35f;
                w.forwardFriction = ff;
                WheelFrictionCurve sf = w.sidewaysFriction;
                sf.stiffness = 1.35f;
                w.sidewaysFriction = sf;
            }
            wheelRadius = radiusSum / wheels.Length;
            if (frontCount > 0 && rearCount > 0)
            {
                wheelbase = Mathf.Max(1.5f, frontZ / frontCount - rearZ / rearCount);
            }
        }

        TryBuildPath();
        if (!ActiveCars.Contains(this)) ActiveCars.Add(this);
    }

    private void OnDestroy()
    {
        ActiveCars.Remove(this);
    }

    private bool TryBuildPath()
    {
        if (pathReady) return true;
        if (movePath == null || movePath.walkPath == null) return false;

        int total = movePath.walkPath.getPointsTotal(0);
        int n = total - 2; // valid loop waypoints are points[1 .. total-2]
        if (n < 4) return false;

        Vector3[] pts = new Vector3[n];
        for (int k = 0; k < n; k++)
        {
            Vector3 p = movePath.walkPath.getNextPoint(movePath.w, k + 1);
            p.y = 0f;
            pts[k] = p;
        }
        float[] cum = new float[n];
        for (int k = 1; k < n; k++) cum[k] = cum[k - 1] + Horizontal(pts[k - 1], pts[k]);
        float len = cum[n - 1] + Horizontal(pts[n - 1], pts[0]);
        if (len < 1f) return false;

        loopPoints = pts;
        cumDist = cum;
        pointCount = n;
        loopLength = len;
        pathReady = true;

        // Signals whose stop line lies on this loop. Each signal may expose several stop lines
        // (a two-way street has one per direction); only the one lying on our lane is used.
        loopPath = movePath.walkPath;
        pathSignals.Clear();
        pathSignalS.Clear();
        pathSignalDecided.Clear();
        pathSignalGo.Clear();
        for (int si = 0; si < TrafficSignalController.All.Count; si++)
        {
            TrafficSignalController sig = TrafficSignalController.All[si];
            if (sig == null || sig.stopLinePoints == null) continue;
            float bestDist = 1.6f;
            float bestS = -1f;
            for (int li = 0; li < sig.stopLinePoints.Length; li++)
            {
                float dist;
                float sAt = NearestPointOnPathS(sig.stopLinePoints[li], out dist);
                if (dist < bestDist) { bestDist = dist; bestS = sAt; }
            }
            if (bestS >= 0f)
            {
                pathSignals.Add(sig);
                pathSignalS.Add(bestS);
                pathSignalDecided.Add(false);
                pathSignalGo.Add(false);
            }
        }

        nearestSegment = FindNearestSegment(rigbody.position, -1);
        lastS = SFromSegment(nearestSegment, rigbody.position);
        progress = 0f;

        // The original SpawnPeople rotation did not survive the Rigidbody spawn in this rebuild
        // (all cars appeared facing +Z), so align the car with the path tangent here.
        Vector3 tangent = loopPoints[(nearestSegment + 1) % pointCount] - loopPoints[nearestSegment];
        tangent.y = 0f;
        if (tangent.sqrMagnitude > 1e-4f)
        {
            Quaternion targetRotation = Quaternion.LookRotation(tangent.normalized, Vector3.up);
            // The prefab's Rigidbody pose (identity) overwrites transform-only rotation at the first
            // physics step, so write both the Transform and the Rigidbody pose, then sync.
            transform.rotation = targetRotation;
            rigbody.rotation = targetRotation;
            rigbody.MoveRotation(targetRotation);
            rigbody.angularVelocity = Vector3.zero;
            rigbody.WakeUp();
            Physics.SyncTransforms();
        }
        return true;
    }

    private void FixedUpdate()
    {
        if (rigbody == null) return;
        if (!pathReady && !TryBuildPath()) return;

        float dt = Time.fixedDeltaTime;
        Vector3 pos = rigbody.position;

        // ---------------------------------------------------------- locate car on centre line
        nearestSegment = FindNearestSegment(pos, nearestSegment);
        float s = SFromSegment(nearestSegment, pos);
        float ds = s - lastS;
        if (ds > loopLength * 0.5f) ds -= loopLength;
        else if (ds < -loopLength * 0.5f) ds += loopLength;
        progress += ds;
        lastS = s;

        Vector3 a = loopPoints[nearestSegment];
        Vector3 b = loopPoints[(nearestSegment + 1) % pointCount];
        Vector3 ab = b - a;
        float ab2 = ab.x * ab.x + ab.z * ab.z;
        float t = ab2 > 1e-5f ? Mathf.Clamp01(((pos.x - a.x) * ab.x + (pos.z - a.z) * ab.z) / ab2) : 0f;
        Vector3 centre = a + ab * t;
        lateralError = Horizontal(pos, centre);

        // ---------------------------------------------------------- safety recovery
        if (pos.y < -1.5f || Vector3.Dot(transform.up, Vector3.up) < 0.35f)
        {
            ResetToPath(nearestSegment, t);
            return;
        }
        if (lateralError > 5.5f)
        {
            offRoadTimer += dt;
            if (offRoadTimer > 1.2f)
            {
                ResetToPath(nearestSegment, t);
                return;
            }
        }
        else
        {
            offRoadTimer = 0f;
        }

        // ---------------------------------------------------------- pure-pursuit steering
        // Look-ahead shrinks from 7 m at cruise to 5 m in corners: a fixed 7 m look-ahead on the
        // 5 m block-loop arcs cuts ~1.3 m inside the lane and leaves only ~2.1 m to cars in the
        // neighbouring (opposing) lane. Never below 5 m — shorter look-aheads oscillate at full lock.
        float lookAhead = Mathf.Clamp(Mathf.Abs(forwardSpeed) * LookAheadTime + 1.0f, LookAheadMin, LookAheadDistance);
        Vector3 target = TargetAtDistance(s + lookAhead);
        Vector3 local = transform.InverseTransformPoint(new Vector3(target.x, pos.y, target.z));
        float ld = Mathf.Max(0.5f, Mathf.Sqrt(local.x * local.x + local.z * local.z));
        float alpha = Mathf.Atan2(local.x, local.z);
        float targetSteer;
        if (Mathf.Cos(alpha) < -0.2f)
        {
            targetSteer = (alpha >= 0f ? 1f : -1f) * MaxSteerDegrees;
        }
        else
        {
            targetSteer = Mathf.Atan(2f * wheelbase * Mathf.Sin(alpha) / ld) * Mathf.Rad2Deg;
            targetSteer = Mathf.Clamp(targetSteer, -MaxSteerDegrees, MaxSteerDegrees);
        }
        steerAngle = Mathf.MoveTowards(steerAngle, targetSteer, SteerSmoothRate * dt);

        // ---------------------------------------------------------- speed planning
        float cruise = Mathf.Min(moveSpeed, CruiseSpeedCap);
        float desired = Mathf.Lerp(cruise, CornerSpeed, Mathf.InverseLerp(2f, 12f, Mathf.Abs(targetSteer)));

        float gap;
        float leadSpeed;
        bool seesCar = ScanAhead(out gap, out leadSpeed);

        // Exact 1D following on the loop: the nearest car ahead in arc-length order sets the gap.
        // This is what keeps a queue behind a stopped car from ever merging into it, even around
        // the tight corners where the forward raycasts can miss the car ahead.
        float pathGap = float.MaxValue;
        float pathLeadSpeed = 0f;
        float myHalfLen = HalfLength;
        for (int k = 0; k < ActiveCars.Count; k++)
        {
            CarAIController other = ActiveCars[k];
            if (other == null || other == this || !other.pathReady) continue;
            // Different loops run in their own lanes and never merge, so only compare cars on the same loop.
            if (other.loopPath != loopPath) continue;
            float dS = Mathf.Repeat(other.lastS - s + loopLength, loopLength);
            if (dS < 0.05f || dS > PathFollowHorizon) continue;
            // 0.15 m safety margin plus 0.5 m extra while turning (cars cut corners slightly, which
            // shortens the real bumper gap compared with the arc-length gap).
            float cornerMargin = Mathf.Abs(steerAngle) > 6f ? 0.5f : 0f;
            float g = dS - myHalfLen - other.HalfLength - 0.15f - cornerMargin;
            if (g < pathGap)
            {
                pathGap = g;
                pathLeadSpeed = Mathf.Max(0f, other.forwardSpeed);
            }
        }
        if (pathGap < gap)
        {
            gap = pathGap;
            leadSpeed = pathLeadSpeed;
            seesCar = true;
        }

        if (seesCar)
        {
            // Distance keeping with a speed-dependent gap: matches the lead car's speed at the
            // desired gap and smoothly backs off below it.
            float desiredGap = FollowGap + Mathf.Max(0f, forwardSpeed) * TimeHeadway;
            float gapError = gap - desiredGap;
            float follow = (gapError >= 0f) ? leadSpeed + gapError * 0.7f + 0.2f : leadSpeed + gapError * 1.6f;
            if (gap <= FollowGap + 0.3f && leadSpeed < 0.3f) follow = 0f;
            // Hard kinematic guard: speed allowed so the car can still stop inside the remaining
            // gap at FollowSafetyDecel, always keeping MinBumperGap between bumpers.
            float hardLimit = Mathf.Sqrt(2f * FollowSafetyDecel * Mathf.Max(0f, gap - MinBumperGap)) + leadSpeed;
            follow = Mathf.Min(follow, hardLimit);
            desired = Mathf.Min(desired, Mathf.Max(0f, follow));
        }

        // ---------------------------------------------------------- traffic signal stop planning
        // The car's own arc-length s and the stop line's s both live on the same loop, so
        // Repeat(stopLineS - s, L) is exactly how far the car still has to drive before the line.
        // The stop/go (dilemma zone) decision is latched ONCE when the light leaves green: a car
        // that cannot stop comfortably at dilemmaDecel commits to going through, every other car
        // follows the stop curve until the next green. This prevents stop/go flip-flopping.
        StoppedBySignal = false;
        DistanceToStopLine = float.MaxValue;
        float signalLimit = float.PositiveInfinity;
        float halfLen = HalfLength;
        for (int i = 0; i < pathSignals.Count; i++)
        {
            TrafficSignalController sig = pathSignals[i];
            if (sig == null) continue;
            float distToStop = Mathf.Repeat(pathSignalS[i] - s, loopLength);
            if (distToStop < DistanceToStopLine) DistanceToStopLine = distToStop;

            if (sig.Phase == TrafficPhase.VehicleGreen)
            {
                pathSignalDecided[i] = false;
                pathSignalGo[i] = false;
                continue;
            }
            if (distToStop > sig.approachRange) continue;

            if (!pathSignalDecided[i])
            {
                pathSignalDecided[i] = true;
                float vNow = Mathf.Max(0f, Vector3.Dot(rigbody.velocity, transform.forward));
                float avail = distToStop - halfLen - sig.stopLineBuffer;
                float needed = avail > 0.3f ? (vNow * vNow) / (2f * avail) : 999f;
                pathSignalGo[i] = needed > sig.dilemmaDecel;
            }
            if (!pathSignalGo[i])
            {
                float limit = sig.StopSpeedLimit(distToStop, halfLen);
                if (limit < signalLimit) signalLimit = limit;
                if (limit <= 0.05f) StoppedBySignal = true;
            }
        }
        if (signalLimit < desired) desired = signalLimit;
        if (StoppedBySignal) desired = Mathf.Min(desired, 0f);

        tempStop = desired < 0.15f;

        // ---------------------------------------------------------- reverse nudge after being stuck
        if (reverseTimer > 0f)
        {
            reverseTimer -= dt;
            ApplySteer(0f);
            float reverseTorque = Mathf.Clamp(1.2f * rigbody.mass * wheelRadius / wheels.Length, 50f, 320f);
            SetDrive(-reverseTorque, 0f);
            forwardSpeed = Vector3.Dot(rigbody.velocity, transform.forward);
            return;
        }

        forwardSpeed = Vector3.Dot(rigbody.velocity, transform.forward);

        if (!seesCar) gap = float.MaxValue;
        if (desired > 1f && Mathf.Abs(forwardSpeed) < 0.2f && gap > 8f)
        {
            stuckTimer += dt;
            if (stuckTimer > 3f)
            {
                reverseTimer = 1.3f;
                stuckTimer = 0f;
            }
        }
        else
        {
            stuckTimer = 0f;
        }

        // ---------------------------------------------------------- longitudinal control
        ApplySteer(steerAngle);

        if (desired < 0.15f && forwardSpeed < 0.4f)
        {
            SetDrive(0f, 900f); // hold still
            return;
        }

        float err = desired - forwardSpeed;
        float accelCmd = Mathf.Clamp(err * 2.4f, -BrakeMax, AccelMax);
        if (accelCmd >= 0f)
        {
            float force = accelCmd * rigbody.mass;
            float torque = Mathf.Clamp(force * wheelRadius / wheels.Length, 0f, 420f);
            SetDrive(torque, 0f);
        }
        else
        {
            float brakeTorque = Mathf.Clamp(-accelCmd * rigbody.mass * wheelRadius / wheels.Length, 0f, 3000f);
            SetDrive(0f, brakeTorque);
        }
    }

    private void ApplySteer(float deg)
    {
        for (int i = 0; i < frontWheels.Count; i++) frontWheels[i].steerAngle = deg;
    }

    private void SetDrive(float motorTorque, float brakeTorque)
    {
        for (int i = 0; i < wheels.Length; i++)
        {
            wheels[i].motorTorque = motorTorque;
            wheels[i].brakeTorque = brakeTorque;
        }
    }

    // Casts three short rays from the front bumper; only cars are treated as obstacles.
    private bool ScanAhead(out float gap, out float leadSpeed)
    {
        gap = float.MaxValue;
        leadSpeed = 0f;
        Vector3 origin = transform.position + Vector3.up * 0.65f + transform.forward * (bc != null ? bc.size.z * 0.42f : 1.85f);
        float reach = Mathf.Max(ObstacleHorizon, distanceToCar + 4f);
        float[] yaws = { 0f, 7f, -7f, 15f, -15f };
        for (int i = 0; i < yaws.Length; i++)
        {
            Vector3 dir = Quaternion.Euler(0f, yaws[i], 0f) * transform.forward;
            RaycastHit[] hits = Physics.RaycastAll(origin, dir, reach);
            for (int h = 0; h < hits.Length; h++)
            {
                Collider col = hits[h].collider;
                if (col == null) continue;
                Transform root = col.transform.root;
                if (root == transform) continue;
                if (!root.CompareTag("Car")) continue;
                // Only cars on our own loop are leaders; cars on other loops drive in separate lanes.
                CarAIController otherCar = root.GetComponent<CarAIController>();
                if (otherCar == null || otherCar.loopPath != loopPath) continue;
                if (hits[h].distance < gap)
                {
                    gap = hits[h].distance;
                    Rigidbody other = root.GetComponent<Rigidbody>();
                    leadSpeed = other != null ? Mathf.Max(0f, Vector3.Dot(other.velocity, transform.forward)) : 0f;
                }
            }
        }
        return gap < float.MaxValue;
    }

    private void ResetToPath(int segment, float t)
    {
        Vector3 target = Vector3.Lerp(loopPoints[segment], loopPoints[(segment + 1) % pointCount], t);
        Vector3 tangent = loopPoints[(segment + 1) % pointCount] - loopPoints[segment];
        tangent.y = 0f;
        if (tangent.sqrMagnitude < 1e-4f) tangent = transform.forward;
        Quaternion q = Quaternion.LookRotation(tangent.normalized, Vector3.up);
        Vector3 p = new Vector3(target.x, 0.08f, target.z);
        transform.SetPositionAndRotation(p, q);
        rigbody.position = p;
        rigbody.rotation = q;
        rigbody.MovePosition(p);
        rigbody.MoveRotation(q);
        rigbody.velocity = Vector3.zero;
        rigbody.angularVelocity = Vector3.zero;
        rigbody.WakeUp();
        Physics.SyncTransforms();
        steerAngle = 0f;
        forwardSpeed = 0f;
        offRoadTimer = 0f;
        stuckTimer = 0f;
        reverseTimer = 0f;
        for (int i = 0; i < pathSignalDecided.Count; i++)
        {
            pathSignalDecided[i] = false;
            pathSignalGo[i] = false;
        }
    }

    // ------------------------------------------------------------------ path sampling helpers
    // Returns the arc-length s of the closest point on the loop and its planar distance to worldPoint.
    private float NearestPointOnPathS(Vector3 worldPoint, out float distance)
    {
        float bestD2 = float.MaxValue;
        float bestS = 0f;
        int n = pointCount;
        for (int k = 0; k < n; k++)
        {
            Vector3 a = loopPoints[k];
            Vector3 b = loopPoints[(k + 1) % n];
            float abx = b.x - a.x, abz = b.z - a.z;
            float ab2 = abx * abx + abz * abz;
            float t = ab2 > 1e-5f ? Mathf.Clamp01(((worldPoint.x - a.x) * abx + (worldPoint.z - a.z) * abz) / ab2) : 0f;
            float cx = a.x + abx * t, cz = a.z + abz * t;
            float dx = worldPoint.x - cx, dz = worldPoint.z - cz;
            float d2 = dx * dx + dz * dz;
            if (d2 < bestD2)
            {
                bestD2 = d2;
                bestS = cumDist[k] + t * SegmentLength(k);
            }
        }
        distance = Mathf.Sqrt(bestD2);
        return bestS;
    }
    private int FindNearestSegment(Vector3 pos, int hint)
    {
        int best = -1;
        float bestD2 = float.MaxValue;
        int n = pointCount;
        if (hint < 0)
        {
            for (int k = 0; k < n; k++) EvalSegment(k, pos, ref best, ref bestD2);
        }
        else
        {
            for (int off = -5; off <= 5; off++)
            {
                int k = (hint + off + n) % n;
                EvalSegment(k, pos, ref best, ref bestD2);
            }
        }
        return best;
    }

    private void EvalSegment(int k, Vector3 pos, ref int best, ref float bestD2)
    {
        Vector3 a = loopPoints[k];
        Vector3 b = loopPoints[(k + 1) % pointCount];
        float abx = b.x - a.x, abz = b.z - a.z;
        float ab2 = abx * abx + abz * abz;
        float t = ab2 > 1e-5f ? Mathf.Clamp01(((pos.x - a.x) * abx + (pos.z - a.z) * abz) / ab2) : 0f;
        float cx = a.x + abx * t, cz = a.z + abz * t;
        float d2 = (pos.x - cx) * (pos.x - cx) + (pos.z - cz) * (pos.z - cz);
        if (d2 < bestD2) { bestD2 = d2; best = k; }
    }

    private float SFromSegment(int k, Vector3 pos)
    {
        Vector3 a = loopPoints[k];
        Vector3 b = loopPoints[(k + 1) % pointCount];
        float abx = b.x - a.x, abz = b.z - a.z;
        float ab2 = abx * abx + abz * abz;
        float t = ab2 > 1e-5f ? Mathf.Clamp01(((pos.x - a.x) * abx + (pos.z - a.z) * abz) / ab2) : 0f;
        return cumDist[k] + t * SegmentLength(k);
    }

    private float SegmentLength(int k)
    {
        if (k + 1 < pointCount) return cumDist[k + 1] - cumDist[k];
        return loopLength - cumDist[k];
    }

    private Vector3 TargetAtDistance(float dist)
    {
        float s = Mathf.Repeat(dist, loopLength);
        int k = pointCount - 1;
        for (int i = 0; i < pointCount; i++)
        {
            if (s < cumDist[i]) { k = i - 1; break; }
        }
        if (k < 0) k = 0;
        float segLen = SegmentLength(k);
        float t = segLen > 1e-4f ? Mathf.Clamp01((s - cumDist[k]) / segLen) : 0f;
        return Vector3.Lerp(loopPoints[k], loopPoints[(k + 1) % pointCount], t);
    }

    private static float Horizontal(Vector3 p, Vector3 q)
    {
        float dx = p.x - q.x, dz = p.z - q.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }
}
