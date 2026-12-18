using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Runtime diagnostics. Idle during normal play.
//   -smokeTest                      : fleet smoke test (2x speed, 54 s)
//   -crossTest [-crossShots <dir>]  : scripted pedestrian-crossing verification on the SOUTH crossing,
//                                     logs [CROSS] lines and captures screenshots
public class TrafficDemoProbe : MonoBehaviour
{
    private static readonly float[] Checkpoints = { 1f, 6f, 12f, 18f, 24f, 30f, 36f, 42f, 48f, 54f };

    private IEnumerator Start()
    {
        string[] args = Environment.GetCommandLineArgs();
        bool smoke = false, crossTest = false;
        string shot = null, shotDir = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "-smokeTest") smoke = true;
            if (args[i] == "-smokeShot" && i + 1 < args.Length) shot = args[i + 1];
            if (args[i] == "-crossTest") crossTest = true;
            if (args[i] == "-crossShots" && i + 1 < args.Length) shotDir = args[i + 1];
        }

        if (crossTest)
        {
            yield return RunCrossingTest(shotDir);
            yield break;
        }
        if (!smoke) yield break;

        Time.timeScale = 2f;
        float previous = 0f;
        for (int c = 0; c < Checkpoints.Length; c++)
        {
            yield return new WaitForSeconds(Checkpoints[c] - previous);
            previous = Checkpoints[c];
            LogStats(Checkpoints[c]);
        }
        if (!string.IsNullOrEmpty(shot))
        {
            yield return new WaitForEndOfFrame();
            ScreenCapture.CaptureScreenshot(shot);
            yield return new WaitForSeconds(0.5f);
        }
        Time.timeScale = 1f;
        Application.Quit();
    }

    // ====================================================================== crossing interaction test (south crossing)
    private IEnumerator RunCrossingTest(string shotDir)
    {
        Time.timeScale = 2f;
        if (!string.IsNullOrEmpty(shotDir)) Directory.CreateDirectory(shotDir);

        TrafficSignalController signal = null;
        for (int i = 0; i < TrafficSignalController.All.Count; i++)
            if (TrafficSignalController.All[i] != null && TrafficSignalController.All[i].displayName == "南口") signal = TrafficSignalController.All[i];
        if (signal == null && TrafficSignalController.All.Count > 0) signal = TrafficSignalController.All[0];
        if (signal == null) { Debug.Log("[CROSS] RESULT FAIL signal controller missing"); Application.Quit(); yield break; }
        PedestrianController ped = signal.pedestrian;
        TrafficCameraRig rig = FindFirstObjectByType<TrafficCameraRig>();
        if (rig != null) rig.SetView(0, true);

        // South crossing geometry (see TrafficSceneBuilder.CrossingSpecs):
        // street along X at z = -32, crossing centre x = 14 -> wait: centre (12, -32);
        // main lane (outer ring, +X) at lat +1.5 (z = -33.5), opposing lane (BR block loop, -X) at lat -1.5 (z = -30.5).
        Vector3 mainDir = new Vector3(1f, 0f, 0f);
        Vector3 right = new Vector3(0f, 0f, -1f);
        Vector3 stopMain = signal.stopLinePoints.Length > 0 ? signal.stopLinePoints[0] : new Vector3(9.7f, 0f, -33.5f);
        Vector3 stopOpp = signal.stopLinePoints.Length > 1 ? signal.stopLinePoints[1] : new Vector3(14.3f, 0f, -30.5f);
        Vector3 centre = (stopMain + stopOpp) * 0.5f;

        yield return new WaitForSeconds(6f);
        LogFleet("before-press");
        if (!string.IsNullOrEmpty(shotDir)) yield return Shot(Path.Combine(shotDir, "01_waiting.png"));

        // Verify the 3D button is actually clickable: a ray through its screen position must hit its collider first.
        bool buttonRaycastHit = false;
        {
            Camera cam = Camera.main;
            if (cam != null && signal.buttonCollider != null)
            {
                Vector3 sp = cam.WorldToScreenPoint(signal.buttonCollider.bounds.center);
                if (sp.z > 0f)
                {
                    RaycastHit hit;
                    buttonRaycastHit = Physics.Raycast(cam.ScreenPointToRay(sp), out hit, 300f) && hit.collider == signal.buttonCollider;
                }
            }
        }
        Debug.Log("[CROSS] buttonRaycastHit=" + buttonRaycastHit);

        bool accepted = signal.RequestCrossing();
        float pressTime = Time.time;
        Debug.Log(string.Format("[CROSS] press t={0:F2} accepted={1} phase={2} greenElapsed={3:F2}",
            pressTime, accepted, signal.Phase, signal.GreenElapsed));

        List<string> phaseLog = new List<string>();
        TrafficPhase lastPhase = signal.Phase;
        float walkStart = -1f, flashStart = -1f, resumeTime = -1f;
        float worstFrontOverLine = -999f;   // pedestrian phases: max distance an approaching car's front is past its stop line
        float maxSpeedInZone = 0f;
        int zoneViolations = 0;
        int passedOnYellow = 0;
        HashSet<CarAIController> passedIds = new HashSet<CarAIController>();
        int heldAtWalkStart = 0;
        int maxHeldBySignal = 0;
        float minHoldGap = float.MaxValue;
        int minStoppedGapHundredths = int.MaxValue;
        float minQueueGap = float.MaxValue;
        string minQueueGapInfo = "";
        float minPairDist = float.MaxValue;    // closest centre-to-centre distance between ANY two cars
        string minPairInfo = "";
        int overlapFrames = 0;                 // frames in which any two cars were closer than 2.2 m centre-to-centre
        float lastLog = -10f;
        bool shotMidWalk = false, shotArrived = false, shotResumed = false, shotQueue = false;
        bool secondPressResult = true;

        while (Time.time - pressTime < 45f)
        {
            float t = Time.time - pressTime;
            TrafficPhase ph = signal.Phase;

            if (ph != lastPhase)
            {
                string evt = string.Format("{0}@{1:F2}", ph, t);
                phaseLog.Add(evt);
                Debug.Log("[CROSS] phase -> " + ph + " at +" + t.ToString("F2") + "s");
                if (ph == TrafficPhase.VehicleYellow) secondPressResult = signal.RequestCrossing(); // must be rejected (already pending)
                if (ph == TrafficPhase.PedestrianWalk)
                {
                    walkStart = Time.time;
                    CarAIController[] carsNow = FindObjectsByType<CarAIController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                    foreach (CarAIController c in carsNow)
                    {
                        float over, gap; bool approaching;
                        if (!LaneInfo(c, centre, mainDir, right, stopMain, stopOpp, out approaching, out over, out gap)) continue;
                        if (!approaching) continue;
                        int gapCm = Mathf.RoundToInt(gap * 100f);
                        if (gapCm < minStoppedGapHundredths) minStoppedGapHundredths = gapCm;
                        if (Mathf.Abs(c.CurrentSpeedMps) < 0.5f) heldAtWalkStart++;
                    }
                }
                if (ph == TrafficPhase.PedestrianFlash) flashStart = Time.time;
                if (ph == TrafficPhase.VehicleGreen && walkStart > 0f && resumeTime < 0f)
                {
                    resumeTime = Time.time;
                    Debug.Log(string.Format("[CROSS] vehicles resume at +{0:F2}s (full pedestrian cycle {1:F2}s)", t, resumeTime - pressTime));
                }
                lastPhase = ph;
            }

            // ---------- all-pairs proximity monitor (cars must never merge into each other)
            {
                CarAIController[] allCars = FindObjectsByType<CarAIController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                float dMin; string dInfo; bool close;
                PairDistance(allCars, out dMin, out dInfo, out close);
                if (dMin < minPairDist) { minPairDist = dMin; minPairInfo = "t=+" + t.ToString("F2") + " " + dInfo; }
                if (close) overlapFrames++;
            }

            // ---------- queue spacing monitor: consecutive cars in each approach lane
            {
                CarAIController[] carsQ = FindObjectsByType<CarAIController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                for (int lane = 0; lane < 2; lane++)
                {
                    float dirSign = lane == 0 ? 1f : -1f; // main lane travels +mainDir, opp lane travels -mainDir
                    Vector3 stopP = lane == 0 ? stopMain : stopOpp;
                    List<CarAIController> q = new List<CarAIController>();
                    List<float> posList = new List<float>();
                    foreach (CarAIController c in carsQ)
                    {
                        Vector3 p = c.transform.position;
                        Vector3 f = c.transform.forward;
                        float fdot = Vector3.Dot(f, mainDir) * dirSign;
                        Vector3 rel = p - stopP;
                        float fwd = Vector3.Dot(rel, mainDir) * dirSign;       // + = past the stop line
                        float lat = Vector3.Dot(p - centre, right) * dirSign;  // + = in this lane
                        // Queue = cars travelling straight down the approach lane. Cars still
                        // rounding the corner arc (heading > ~20° off the lane) are excluded:
                        // their forward projection understates the along-path bumper gap.
                        if (fdot > 0.94f && lat > 0.5f && lat < 2.5f && fwd < 0.6f && fwd > -45f)
                        {
                            q.Add(c);
                            posList.Add(fwd);
                        }
                    }
                    for (int i = 0; i < q.Count; i++)
                    {
                        for (int j = i + 1; j < q.Count; j++)
                        {
                            // whichever is further ahead (larger fwd) is the leader
                            int li = posList[i] > posList[j] ? i : j;
                            int fi = li == i ? j : i;
                            float g = (posList[li] - posList[fi]) - HalfLength(q[li]) - HalfLength(q[fi]);
                            if (g < minQueueGap)
                            {
                                minQueueGap = g;
                                minQueueGapInfo = string.Format("t=+{0:F2} {1} lane lead=({2:F1},{3:F2}) follow=({4:F1},{5:F2})", t,
                                    lane == 0 ? "main" : "opp",
                                    q[li].transform.position.x, q[li].transform.position.z,
                                    q[fi].transform.position.x, q[fi].transform.position.z);
                            }
                        }
                    }
                }
            }

            // ---------- invariant checks while vehicles must be held
            if (signal.CarsMustStop)
            {
                CarAIController[] cars = FindObjectsByType<CarAIController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                int heldThisTick = 0;
                foreach (CarAIController c in cars)
                {
                    float over, gap; bool approaching;
                    bool onApproach = LaneInfo(c, centre, mainDir, right, stopMain, stopOpp, out approaching, out over, out gap);

                    bool pedestrianPhase = signal.Phase == TrafficPhase.PedestrianWalk || signal.Phase == TrafficPhase.PedestrianFlash || signal.Phase == TrafficPhase.AllRedBeforeVehicle;
                    if (onApproach && approaching)
                    {
                        if (pedestrianPhase) worstFrontOverLine = Mathf.Max(worstFrontOverLine, over);
                        if (c.StoppedBySignal && gap < minHoldGap) minHoldGap = gap;
                    }
                    // cars that choose to clear the crossing during yellow / all-red
                    if (onApproach && over > 0.3f && over < 9f && Mathf.Abs(Vector3.Dot(c.transform.position - centre, mainDir)) < 12f)
                    {
                        if (passedIds.Add(c)) passedOnYellow++;
                    }
                    if (c.StoppedBySignal) heldThisTick++;

                    if (signal.Phase == TrafficPhase.PedestrianWalk || signal.Phase == TrafficPhase.PedestrianFlash)
                    {
                        if (CarOverlapsZone(c, signal.conflictMinX, signal.conflictMaxX, signal.conflictMinZ, signal.conflictMaxZ, HalfLength(c)))
                        {
                            zoneViolations++;
                            maxSpeedInZone = Mathf.Max(maxSpeedInZone, Mathf.Abs(c.CurrentSpeedMps));
                            Debug.Log(string.Format("[CROSS] ZONE VIOLATION phase={0} car pos={1} v={2:F2}", signal.Phase, c.transform.position.ToString("F2"), c.CurrentSpeedMps));
                        }
                    }
                }
                if (heldThisTick > maxHeldBySignal) maxHeldBySignal = heldThisTick;
            }

            // ---------- screenshots at the interesting beats
            if (!string.IsNullOrEmpty(shotDir))
            {
                if (ped != null && ped.State == PedestrianController.PedestrianState.Crossing)
                {
                    float z = ped.transform.position.z;
                    if (!shotMidWalk && z > -33.6f && z < -31.4f)
                    {
                        shotMidWalk = true;
                        yield return Shot(Path.Combine(shotDir, "02_red_walking.png"));
                    }
                }
                if (!shotArrived && ped != null && ped.HasArrived && signal.Phase == TrafficPhase.PedestrianWalk)
                {
                    shotArrived = true;
                    yield return Shot(Path.Combine(shotDir, "03_arrived.png"));
                }
                if (!shotQueue && (signal.Phase == TrafficPhase.PedestrianWalk || signal.Phase == TrafficPhase.PedestrianFlash))
                {
                    CarAIController[] carsQ2 = FindObjectsByType<CarAIController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
                    int stoppedInQueue = 0;
                    foreach (CarAIController c in carsQ2)
                    {
                        float over, gap; bool approaching;
                        if (!LaneInfo(c, centre, mainDir, right, stopMain, stopOpp, out approaching, out over, out gap)) continue;
                        if (approaching && Mathf.Abs(c.CurrentSpeedMps) < 0.5f) stoppedInQueue++;
                    }
                    if (stoppedInQueue >= 2)
                    {
                        shotQueue = true;
                        yield return Shot(Path.Combine(shotDir, "03b_queue.png"));
                    }
                }
                if (!shotResumed && resumeTime > 0f && Time.time - resumeTime > 2.5f)
                {
                    shotResumed = true;
                    yield return Shot(Path.Combine(shotDir, "04_resumed.png"));
                }
            }

            if (t - lastLog >= 1.0f)
            {
                lastLog = t;
                LogPhaseTick(signal, ped, t, worstFrontOverLine);
            }

            if (resumeTime > 0f && Time.time - resumeTime > 7f) break;
            yield return null;
        }

        yield return new WaitForSeconds(0.5f);
        LogFleet("after-resume");
        if (!string.IsNullOrEmpty(shotDir)) yield return Shot(Path.Combine(shotDir, "05_final.png"));

        // overview screenshot with every crossing visible
        if (!string.IsNullOrEmpty(shotDir) && rig != null)
        {
            rig.SetView(rig.overviewIndex, true);
            yield return new WaitForSeconds(0.8f);
            yield return Shot(Path.Combine(shotDir, "06_overview.png"));
        }

        CarAIController[] finalCars = FindObjectsByType<CarAIController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        int finalMoving = 0;
        foreach (CarAIController c in finalCars)
        {
            if (Mathf.Abs(c.CurrentSpeedMps) > 1.0f) { finalMoving++; continue; }
            Debug.Log(string.Format("[CROSS] notMoving car={0} loop={1} pos={2} fwd={3} v={4:F2} lat={5:F2} stoppedBySignal={6} tempStop={7} distToStop={8:F1} reversing={9}",
                c.name, c.LoopName, c.transform.position.ToString("F1"), c.transform.forward.ToString("F2"), c.CurrentSpeedMps, c.LateralError,
                c.StoppedBySignal, c.TEMP_STOP, c.DistanceToStopLine, c.IsReversing));
        }

        // ------------------------------------------------------------ verdict
        List<string> failures = new List<string>();
        if (!buttonRaycastHit) failures.Add("button collider not hit by a camera ray through its screen position");
        if (!accepted) failures.Add("first press was not accepted");
        if (secondPressResult) failures.Add("press during pending cycle was wrongly accepted");
        if (walkStart < 0f) failures.Add("pedestrian walk phase never started");
        if (flashStart < 0f) failures.Add("pedestrian flash phase never started");
        if (resumeTime < 0f) failures.Add("vehicle green never resumed");
        if (ped == null || !ped.HasArrived) failures.Add("pedestrian did not arrive at far sidewalk");
        if (worstFrontOverLine > 0.30f) failures.Add(string.Format("car front crossed stop line during pedestrian phase by {0:F2}m", worstFrontOverLine));
        if (zoneViolations > 0) failures.Add(string.Format("{0} car(s) overlapped the crosswalk during pedestrian walk (max v={1:F2})", zoneViolations, maxSpeedInZone));
        if (maxHeldBySignal < 1) failures.Add("no car was held at the stop line during the red phase");
        if (finalCars.Length == 0 || finalMoving < finalCars.Length) failures.Add(string.Format("only {0}/{1} cars moving after vehicles resumed", finalMoving, finalCars.Length));
        if (minQueueGap < 0.4f) failures.Add(string.Format("queued cars too close / overlapping: min bumper gap {0:F2}m ({1})", minQueueGap, minQueueGapInfo));
        if (minPairDist < 2.2f || overlapFrames > 0) failures.Add(string.Format("cars closer than 2.2m: min centre distance {0:F2}m ({1}), {2} frame(s)", minPairDist, minPairInfo, overlapFrames));

        string[] expectedOrder = { "VehicleYellow", "AllRedBeforeWalk", "PedestrianWalk", "PedestrianFlash", "AllRedBeforeVehicle", "VehicleGreen" };
        int idx = 0;
        foreach (string evt in phaseLog)
            if (idx < expectedOrder.Length && evt.StartsWith(expectedOrder[idx])) idx++;
        if (idx < expectedOrder.Length) failures.Add("phase sequence incomplete: " + string.Join(", ", phaseLog.ToArray()));

        Debug.Log(string.Format(
            "[CROSS] METRICS buttonRaycastHit={0} press={1} accepted={2} passedOnYellow={3} worstFrontOverLineDuringWalk={4:F2}m maxSpeedInZone={5:F2}m/s zoneViolations={6} heldAtWalkStart={7} maxHeldBySignal={8} minHoldGap={9:F2}m minStoppedGap={10:F2}m minQueueGap={11:F2}m ({12}) minPairDist={13:F2}m ({14}) overlapFrames={15} pedestrianArrived={16} finalMoving={17}/{18} cycle={19:F2}s sequence=[{20}]",
            buttonRaycastHit, accepted, accepted, passedOnYellow, worstFrontOverLine, maxSpeedInZone, zoneViolations, heldAtWalkStart, maxHeldBySignal,
            minHoldGap == float.MaxValue ? -1f : minHoldGap,
            minStoppedGapHundredths == int.MaxValue ? -1f : minStoppedGapHundredths / 100f,
            minQueueGap == float.MaxValue ? -1f : minQueueGap, minQueueGapInfo,
            minPairDist == float.MaxValue ? -1f : minPairDist, minPairInfo, overlapFrames,
            ped != null && ped.HasArrived, finalMoving, finalCars.Length,
            resumeTime > 0f && pressTime > 0f ? resumeTime - pressTime : -1f,
            string.Join(", ", phaseLog.ToArray())));

        if (failures.Count == 0)
            Debug.Log("[CROSS] RESULT PASS all checks passed");
        else
            Debug.Log("[CROSS] RESULT FAIL " + string.Join(" | ", failures.ToArray()));

        Time.timeScale = 1f;
        Application.Quit();
    }

    // Returns true if the car is in either approach lane near the crossing; outputs whether it is
    // still behind its stop line ("approaching"), how far its front bumper is past the stop line
    // ("over", negative = still behind) and the bumper gap to the stop line ("gap").
    private static bool LaneInfo(CarAIController c, Vector3 centre, Vector3 mainDir, Vector3 right, Vector3 stopMain, Vector3 stopOpp,
        out bool approaching, out float over, out float gap)
    {
        approaching = false; over = -999f; gap = 999f;
        Vector3 p = c.transform.position;
        Vector3 f = c.transform.forward;
        Vector3 relC = p - centre;
        float lat = Vector3.Dot(relC, right);
        float fdot = Vector3.Dot(f, mainDir);
        float half = HalfLength(c);
        bool mainLane = lat > 0.2f && lat < 2.9f && fdot > 0.6f;
        bool oppLane = lat < -0.2f && lat > -2.9f && fdot < -0.6f;
        if (!mainLane && !oppLane) return false;

        Vector3 stopP = mainLane ? stopMain : stopOpp;
        Vector3 dir = mainLane ? mainDir : -mainDir;
        Vector3 front = p + f * half;
        Vector3 d = front - stopP;
        over = d.x * dir.x + d.z * dir.z;
        gap = -over;
        // "approaching" = centre still before the stop line and within 60 m
        float centreProj = (p.x - stopP.x) * dir.x + (p.z - stopP.z) * dir.z;
        approaching = centreProj < 0f && centreProj > -60f;
        return true;
    }

    // Closest centre-to-centre (XZ) distance between any two cars; close=true if any pair is under 2.2 m.
    private static void PairDistance(CarAIController[] cars, out float minDist, out string info, out bool close)
    {
        minDist = float.MaxValue; info = ""; close = false;
        for (int i = 0; i < cars.Length; i++)
        {
            Vector3 a = cars[i].transform.position;
            for (int j = i + 1; j < cars.Length; j++)
            {
                Vector3 b = cars[j].transform.position;
                float dx = a.x - b.x, dz = a.z - b.z;
                float d = Mathf.Sqrt(dx * dx + dz * dz);
                if (d < minDist)
                {
                    minDist = d;
                    info = string.Format("{0}({1:F1},{2:F2}) {3}({4:F1},{5:F2})", cars[i].LoopName, a.x, a.z, cars[j].LoopName, b.x, b.z);
                }
                if (d < 2.2f) close = true;
            }
        }
        if (cars.Length < 2) minDist = -1f;
    }

    private static float HalfLength(CarAIController c)
    {
        BoxCollider bc = c.GetComponent<BoxCollider>();
        return bc != null ? bc.size.z * 0.5f : 1.85f;
    }

    private static bool CarOverlapsZone(CarAIController c, float minX, float maxX, float minZ, float maxZ, float halfLen)
    {
        Vector3 p = c.transform.position;
        Vector3 f = c.transform.forward; f.y = 0f; f.Normalize();
        Vector3 r = new Vector3(f.z, 0f, -f.x);
        float halfW = 0.85f;
        for (int i = -2; i <= 2; i++)
        {
            for (int j = -1; j <= 1; j++)
            {
                Vector3 s = p + f * (halfLen * i / 2f) + r * (halfW * j);
                if (s.x >= minX && s.x <= maxX && s.z >= minZ && s.z <= maxZ) return true;
            }
        }
        return false;
    }

    private static IEnumerator Shot(string path)
    {
        yield return new WaitForEndOfFrame();
        ScreenCapture.CaptureScreenshot(path);
        yield return null;
        yield return new WaitForSeconds(0.12f);
    }

    private static string PhaseCn(TrafficSignalController s)
    {
        switch (s.Phase)
        {
            case TrafficPhase.VehicleGreen: return s.RequestPending ? "车绿(保持)" : "车绿";
            case TrafficPhase.VehicleYellow: return "车黄";
            case TrafficPhase.AllRedBeforeWalk: return "全红";
            case TrafficPhase.PedestrianWalk: return "行人绿";
            case TrafficPhase.PedestrianFlash: return "行人绿闪";
            case TrafficPhase.AllRedBeforeVehicle: return "全红";
        }
        return "?";
    }

    private static void LogPhaseTick(TrafficSignalController signal, PedestrianController ped, float t, float worstFront)
    {
        CarAIController[] cars = FindObjectsByType<CarAIController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        int moving = 0, held = 0;
        float avgV = 0f;
        foreach (CarAIController c in cars)
        {
            float v = Mathf.Abs(c.CurrentSpeedMps);
            avgV += v;
            if (v > 0.8f) moving++;
            if (c.StoppedBySignal || c.TEMP_STOP) held++;
        }
        string pedInfo = ped == null ? "null" : string.Format("{0} z={1:F2}", ped.State, ped.transform.position.z);
        Debug.Log(string.Format("[CROSS] t=+{0:F2} phase={1} moving={2}/{3} held={4} avgV={5:F2} worstFrontOverLine={6:F2} ped={7} signal={8}",
            t, PhaseCn(signal), moving, cars.Length, held, cars.Length > 0 ? avgV / cars.Length : 0f, worstFront,
            pedInfo, signal.CarsMustStop ? "STOP" : "GO"));
    }

    private static void LogFleet(string tag)
    {
        CarAIController[] cars = FindObjectsByType<CarAIController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        int moving = 0, lapped = 0;
        float sumV = 0f;
        int minLap = int.MaxValue, maxLap = 0;
        foreach (CarAIController c in cars)
        {
            float v = Mathf.Abs(c.CurrentSpeedMps);
            sumV += v;
            if (v > 0.8f) moving++;
            int lap = c.CompletedLaps;
            minLap = Mathf.Min(minLap, lap); maxLap = Mathf.Max(maxLap, lap);
            if (lap >= 1) lapped++;
        }
        Debug.Log(string.Format("[CROSS] fleet({0}) cars={1} moving={2} avgV={3:F2} laps={4}..{5} lapped={6}",
            tag, cars.Length, moving, cars.Length > 0 ? sumV / cars.Length : 0f,
            cars.Length > 0 ? minLap : 0, maxLap, lapped));
    }

    // ====================================================================== original smoke test
    private static void LogStats(float simTime)
    {
        CarAIController[] cars = FindObjectsByType<CarAIController>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        int moving = 0, inactive = 0, offRoad = 0, reversing = 0, atLeastOneLap = 0;
        float sumSpeed = 0f, maxLateral = 0f, minY = float.MaxValue, maxY = float.MinValue;
        int minLap = int.MaxValue, maxLap = 0;
        foreach (CarAIController c in cars)
        {
            if (!c.gameObject.activeSelf) inactive++;
            float v = Mathf.Abs(c.CurrentSpeedMps);
            sumSpeed += v;
            if (v > 1.0f) moving++;
            if (c.LateralError > 3.2f)
            {
                offRoad++;
                Debug.Log(string.Format("[SMOKE] offRoad car pos={0} v={1:F2} steer={2:F1} lat={3:F2} progress={4:F1}",
                    c.transform.position.ToString("F1"), c.CurrentSpeedMps, c.SteerDegrees, c.LateralError, c.ProgressMetres));
            }
            if (c.IsReversing) reversing++;
            maxLateral = Mathf.Max(maxLateral, c.LateralError);
            float y = c.transform.position.y;
            minY = Mathf.Min(minY, y); maxY = Mathf.Max(maxY, y);
            int laps = c.CompletedLaps;
            minLap = Mathf.Min(minLap, laps); maxLap = Mathf.Max(maxLap, laps);
            if (laps >= 1) atLeastOneLap++;
        }
        float minPairD; string pairInfo; bool anyClose;
        PairDistance(cars, out minPairD, out pairInfo, out anyClose);
        Debug.Log(string.Format(
            "[SMOKE] t={0:00}s cars={1} inactive={2} moving={3} avgV={4:F2} maxLat={5:F2} offRoad={6} reversing={7} y=[{8:F2},{9:F2}] laps={10}..{11} lapped={12} minPairDist={13:F2}m overlapNow={14}",
            simTime, cars.Length, inactive, moving, cars.Length > 0 ? sumSpeed / cars.Length : 0f,
            maxLateral, offRoad, reversing, cars.Length > 0 ? minY : 0f, cars.Length > 0 ? maxY : 0f,
            cars.Length > 0 ? minLap : 0, maxLap, atLeastOneLap, minPairD, anyClose));
    }
}
