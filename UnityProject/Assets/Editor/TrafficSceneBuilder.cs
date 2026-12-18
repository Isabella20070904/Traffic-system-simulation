using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

// Rebuilds the "suburban block" digital demo scene:
//   * 3x3 street grid (= 2x2 blocks, 9 intersections), Kenney roads / houses / trees / streetlights
//   * 5 disjoint clockwise traffic loops (no lane sharing or merging):
//       - outer ring loop (12 cars, right-hand lane at +/-33.5)
//       - 4 block loops around each block (5 cars each, two-way traffic on both middle streets,
//         opposite lane on the outer streets; middle cross gets traffic in both directions)
//   * 4 pedestrian crossings (south / east / north / west, mid-block on the outer streets):
//       zebra stripes + stop lines for BOTH directions + signal pole (double vehicle heads,
//       pedestrian head, push button) + realistic pedestrian (Rocketbox) + crossing state machine
public static class TrafficSceneBuilder
{
    private const string ScenePath = "Assets/Scenes/TrafficDemo.unity";
    private const float S = 8f;           // 1 tile cell = 8 m
    private const float Half = 32f;       // outer street centre lines at x,z = +/-32 (cells i = 0 and 8)
    private const float RoadY = 0.008f;
    private const float CarriageHalf = 3.2f;
    private const float LaneOffset = 1.5f; // right-hand lane centre offset from the street centre line
    private const string RoadStraight = "Assets/Art/RoadKit/models/road_straight.fbx";
    private const string RoadCrossroad = "Assets/Art/RoadKit/models/road_crossroad.fbx";
    private const string LightFbx = "Assets/Art/RoadKit/models/light_square.fbx";

    private const string PersonDir = "Assets/Art/People/Rocketbox_Male_Adult_01/";
    private const string PersonAvatar = PersonDir + "Male_Adult_01.fbx";
    private const string PersonWalk = PersonDir + "m_walk_neutral.max.fbx";
    private const string PersonIdle = PersonDir + "m_idle_neutral_01.max.fbx";

    // A pedestrian crossing on an outer street, mid-block.
    private class CrossingSpec
    {
        public string name;      // 南口 / 东口 / 北口 / 西口
        public Vector3 center;   // road centre-line crossing point (y = 0)
        public Vector3 mainDir;  // travel direction of the outer ring loop (unit, horizontal)
        public Vector3 outward;  // from the road centre toward the "home" sidewalk (where the pedestrian waits)
        public Vector3 Right { get { return new Vector3(mainDir.z, 0f, -mainDir.x); } }
    }

    private class PersonAssets
    {
        public AnimatorController controller;
        public Material body, head, hair;
    }

    private static List<CrossingSpec> CrossingSpecs()
    {
        return new List<CrossingSpec>
        {
            new CrossingSpec { name = "南口", center = new Vector3(12f, 0f, -32f),  mainDir = new Vector3(1f, 0f, 0f),  outward = new Vector3(0f, 0f, -1f) },
            new CrossingSpec { name = "东口", center = new Vector3(32f, 0f, 12f),   mainDir = new Vector3(0f, 0f, 1f),  outward = new Vector3(1f, 0f, 0f) },
            new CrossingSpec { name = "北口", center = new Vector3(-12f, 0f, 32f),  mainDir = new Vector3(-1f, 0f, 0f), outward = new Vector3(0f, 0f, 1f) },
            new CrossingSpec { name = "西口", center = new Vector3(-32f, 0f, -12f), mainDir = new Vector3(0f, 0f, -1f), outward = new Vector3(-1f, 0f, 0f) },
        };
    }

    [MenuItem("Tools/Traffic Simulation/Build Demo Scene")]
    public static void Build()
    {
        Directory.CreateDirectory("Assets/Scenes");
        Directory.CreateDirectory("Assets/Prefabs/Cars");
        Directory.CreateDirectory("Assets/Materials");
        Directory.CreateDirectory("Assets/Animations");
        AssetDatabase.Refresh();

        EnsureTag("TrafficLines");
        EnsureTag("Car");
        EnsureLayer(8, "Cars");
        EnsureLayer(9, "People");

        Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        List<CrossingSpec> specs = CrossingSpecs();

        // ------------------------------------------------------------------ ground
        Material groundMat = SaveMaterial("GroundSlate", new Color(0.23f, 0.25f, 0.29f), 0f, 0.08f);
        GameObject env = new GameObject("Environment");

        GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.name = "Ground";
        ground.transform.SetParent(env.transform, false);
        ground.transform.position = new Vector3(0f, 0f, 20f);
        ground.transform.localScale = new Vector3(60f, 1f, 60f); // 600 m x 600 m
        ground.GetComponent<Renderer>().sharedMaterial = groundMat;

        // ------------------------------------------------------------------ roads: 9 x 9 cell grid
        Transform roads = new GameObject("Roads").transform;
        roads.SetParent(env.transform, false);
        int roadCount = 0;
        for (int i = 0; i < 9; i++)
        {
            for (int j = 0; j < 9; j++)
            {
                bool colStreet = (i % 4) == 0;
                bool rowStreet = (j % 4) == 0;
                if (!colStreet && !rowStreet) continue;
                Vector3 pos = new Vector3(CellX(i), RoadY, CellZ(j));
                if (colStreet && rowStreet)
                    PlaceModel(RoadCrossroad, "Road_Cross_" + i + "_" + j, roads, pos, 0f, new Vector3(S, 1f, S));
                else if (rowStreet)
                    PlaceModel(RoadStraight, "Road_H_" + i + "_" + j, roads, pos, 0f, new Vector3(S, 1f, S));
                else
                    PlaceModel(RoadStraight, "Road_V_" + i + "_" + j, roads, pos, 90f, new Vector3(S, 1f, S));
                roadCount++;
            }
        }
        float roadTopY = 0f;
        foreach (Renderer rr in roads.GetComponentsInChildren<Renderer>())
            roadTopY = Mathf.Max(roadTopY, rr.bounds.max.y);

        // ------------------------------------------------------------------ street lights on sidewalks
        Transform lightsRoot = new GameObject("Streetlights").transform;
        lightsRoot.SetParent(env.transform, false);
        float lightY = RoadY + 0.02f;
        float side = 3.6f;
        int lightCount = 0;
        for (int i = 0; i < 9; i++)
        {
            for (int j = 0; j < 9; j++)
            {
                bool colStreet = (i % 4) == 0;
                bool rowStreet = (j % 4) == 0;
                if (colStreet == rowStreet) continue;
                float x = CellX(i);
                float z = CellZ(j);
                bool positiveSide = ((i + j) % 2) == 0;
                Vector3 lp;
                float yaw;
                if (rowStreet)
                {
                    if (positiveSide) { lp = new Vector3(x, lightY, z + side); yaw = 0f; }
                    else { lp = new Vector3(x, lightY, z - side); yaw = 180f; }
                }
                else
                {
                    if (positiveSide) { lp = new Vector3(x + side, lightY, z); yaw = 90f; }
                    else { lp = new Vector3(x - side, lightY, z); yaw = 270f; }
                }
                if (NearAnyCrossing(lp, specs, 7.5f)) continue; // keep the crossing areas uncluttered
                PlaceModel(LightFbx, "Light_" + i + "_" + j, lightsRoot, lp, yaw, new Vector3(S, S, S));
                lightCount++;
            }
        }

        // ------------------------------------------------------------------ buildings
        Transform buildingsRoot = new GameObject("Buildings").transform;
        buildingsRoot.SetParent(env.transform, false);
        string[] suburbModels = {
            "Assets/Art/SuburbanKit/models/building-type-a.fbx",
            "Assets/Art/SuburbanKit/models/building-type-c.fbx",
            "Assets/Art/SuburbanKit/models/building-type-f.fbx",
            "Assets/Art/SuburbanKit/models/building-type-h.fbx",
            "Assets/Art/SuburbanKit/models/building-type-k.fbx",
            "Assets/Art/SuburbanKit/models/building-type-n.fbx",
        };
        int buildingIndex = 0;
        float[] blockCentres = { -16f, 16f };
        float houseScale = 7.4f;
        float[,] houseOffsets = {
            { -5.55f, 5.15f, 0f }, { 5.55f, 5.15f, 0f },
            { -5.55f, -5.15f, 180f }, { 5.55f, -5.15f, 180f },
        };
        foreach (float cz in blockCentres)
        {
            foreach (float cx in blockCentres)
            {
                for (int h = 0; h < houseOffsets.GetLength(0); h++)
                {
                    PlaceModel(suburbModels[buildingIndex % suburbModels.Length],
                        "House_Block_" + buildingIndex, buildingsRoot,
                        new Vector3(cx + houseOffsets[h, 0], 0f, cz + houseOffsets[h, 1]),
                        houseOffsets[h, 2], Vector3.one * houseScale);
                    buildingIndex++;
                }
            }
        }
        float[] ringPositions = { -28f, -14f, 0f, 14f, 28f };
        float outerOffset = 46.5f;
        for (int k = 0; k < ringPositions.Length; k++)
        {
            float p = ringPositions[k];
            PlaceModel(suburbModels[buildingIndex++ % suburbModels.Length], "House_N_" + k, buildingsRoot, new Vector3(p, 0f, outerOffset), 180f, Vector3.one * houseScale);
            // south row is pushed 3 m further back so the south crossing camera has a clean foreground
            PlaceModel(suburbModels[buildingIndex++ % suburbModels.Length], "House_S_" + k, buildingsRoot, new Vector3(p, 0f, -outerOffset - 3f), 0f, Vector3.one * houseScale);
            PlaceModel(suburbModels[buildingIndex++ % suburbModels.Length], "House_E_" + k, buildingsRoot, new Vector3(outerOffset, 0f, p), 270f, Vector3.one * houseScale);
            PlaceModel(suburbModels[buildingIndex++ % suburbModels.Length], "House_W_" + k, buildingsRoot, new Vector3(-outerOffset, 0f, p), 90f, Vector3.one * houseScale);
        }

        // ------------------------------------------------------------------ trees
        Transform treesRoot = new GameObject("Trees").transform;
        treesRoot.SetParent(env.transform, false);
        string treeLarge = "Assets/Art/SuburbanKit/models/tree-large.fbx";
        string treeSmall = "Assets/Art/SuburbanKit/models/tree-small.fbx";
        List<Vector4> treeList = new List<Vector4>();
        foreach (float cz in blockCentres)
        {
            foreach (float cx in blockCentres)
            {
                treeList.Add(new Vector4(cx - 7.4f, cz + 0.2f, 6.2f, 20f));
                treeList.Add(new Vector4(cx + 7.4f, cz - 0.2f, 5.6f, 140f));
                treeList.Add(new Vector4(cx - 5.4f, cz + 10.7f, 4.2f, 35f));
                treeList.Add(new Vector4(cx + 5.4f, cz + 10.7f, 4.0f, 200f));
                treeList.Add(new Vector4(cx - 5.4f, cz - 10.7f, 4.1f, 260f));
                treeList.Add(new Vector4(cx + 5.4f, cz - 10.7f, 4.3f, 80f));
            }
        }
        float[] gapPositions = { -21f, -7f, 7f, 21f };
        for (int k = 0; k < gapPositions.Length; k++)
        {
            float p = gapPositions[k];
            treeList.Add(new Vector4(p, outerOffset, 5.4f, 15f * k));
            treeList.Add(new Vector4(p, -outerOffset - 3f, 5.4f, 15f * k + 45f));
            treeList.Add(new Vector4(outerOffset, p, 5.4f, 15f * k + 90f));
            treeList.Add(new Vector4(-outerOffset, p, 5.4f, 15f * k + 135f));
        }
        float[] corners = { -43f, 43f };
        foreach (float tx in corners)
            foreach (float tz in corners)
                treeList.Add(new Vector4(tx, tz, 6.5f, 30f));
        for (int t = 0; t < treeList.Count; t++)
        {
            Vector4 v = treeList[t];
            string model = (t % 2 == 0) ? treeLarge : treeSmall;
            PlaceModel(model, "Tree_" + t, treesRoot, new Vector3(v.x, 0f, v.y), v.w, Vector3.one * v.z);
        }

        // ------------------------------------------------------------------ car prefabs
        // 1.35 instead of 1.7: smaller cars leave visible air between vehicles in a lane and in a queue
        GameObject[] carPrefabs = {
            BuildCarPrefab("Assets/Art/CarKit/models/sedan.fbx", "Car_sedan", 1.35f),
            BuildCarPrefab("Assets/Art/CarKit/models/suv.fbx", "Car_suv", 1.35f),
            BuildCarPrefab("Assets/Art/CarKit/models/taxi.fbx", "Car_taxi", 1.35f),
            BuildCarPrefab("Assets/Art/CarKit/models/hatchback-sports.fbx", "Car_hatchback", 1.35f),
            BuildCarPrefab("Assets/Art/CarKit/models/van.fbx", "Car_van", 1.35f),
        };

        // ------------------------------------------------------------------ pedestrian crossings (4)
        Material markingMat = SaveMaterial("MarkingWhite", new Color(0.93f, 0.93f, 0.90f), 0f, 0.15f);
        Transform crossingRoot = new GameObject("Crosswalks").transform;
        crossingRoot.SetParent(env.transform, false);

        PersonAssets personAssets = PreparePersonAssets();
        TrafficSignalController[] signals = new TrafficSignalController[specs.Count];
        for (int k = 0; k < specs.Count; k++)
        {
            CrossingSpec spec = specs[k];
            BuildCrosswalkMarkings(crossingRoot, roadTopY, markingMat, spec);
            TrafficSignalController sig = BuildSignalPole(spec, roadTopY);
            PedestrianController ped = BuildPedestrian(spec, roadTopY, personAssets);
            sig.pedestrian = ped;
            signals[k] = sig;
        }

        // ------------------------------------------------------------------ traffic loops (outer ring + 4 block loops)
        BuildLoopPath("TrafficPath_Outer", BuildOuterLoopPoints(0.03f), carPrefabs, 12, 7.2f, 2.0f);
        BuildLoopPath("TrafficPath_BL", BuildBlockLoopPoints(-32f, -32f, 0.03f), carPrefabs, 5, 6.2f, 1.5f);
        BuildLoopPath("TrafficPath_BR", BuildBlockLoopPoints(0f, -32f, 0.03f), carPrefabs, 5, 6.2f, 1.5f);
        BuildLoopPath("TrafficPath_TL", BuildBlockLoopPoints(-32f, 0f, 0.03f), carPrefabs, 5, 6.2f, 1.5f);
        BuildLoopPath("TrafficPath_TR", BuildBlockLoopPoints(0f, 0f, 0.03f), carPrefabs, 5, 6.2f, 1.5f);

        // ------------------------------------------------------------------ sun & camera views
        GameObject sunGo = new GameObject("Sun");
        Light sun = sunGo.AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.intensity = 1.15f;
        sun.shadows = LightShadows.Soft;
        sunGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Skybox;
        RenderSettings.fog = false;

        int viewCount = specs.Count + 1; // 4 crossings + overview
        Vector3[] viewPos = new Vector3[viewCount];
        Vector3[] viewEuler = new Vector3[viewCount];
        float[] viewFov = new float[viewCount];
        for (int k = 0; k < specs.Count; k++)
        {
            CrossingSpec spec = specs[k];
            Vector3 pos = spec.center - spec.mainDir * 21.3f + spec.outward * 8.5f + Vector3.up * 9.8f;
            Vector3 target = spec.center - spec.mainDir * 3.0f + spec.outward * 0.8f + Vector3.up * 0.4f;
            Quaternion rot = Quaternion.LookRotation(target - pos);
            viewPos[k] = pos;
            viewEuler[k] = rot.eulerAngles;
            viewFov[k] = 46f;
        }
        viewPos[viewCount - 1] = new Vector3(0f, 80f, -96f);
        viewEuler[viewCount - 1] = new Vector3(41f, 0f, 0f);
        viewFov[viewCount - 1] = 50f;

        GameObject camGo = new GameObject("Main Camera");
        camGo.tag = "MainCamera";
        Camera cam = camGo.AddComponent<Camera>();
        cam.fieldOfView = viewFov[0];
        cam.nearClipPlane = 0.3f;
        cam.farClipPlane = 500f;
        camGo.transform.position = viewPos[0];
        camGo.transform.rotation = Quaternion.Euler(viewEuler[0]);
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.23f, 0.25f, 0.29f);
        camGo.AddComponent<AudioListener>();

        TrafficCameraRig rig = camGo.AddComponent<TrafficCameraRig>();
        rig.cam = cam;
        rig.viewPositions = viewPos;
        rig.viewEulers = viewEuler;
        rig.viewFovs = viewFov;
        rig.overviewIndex = viewCount - 1;
        rig.currentView = 0;

        // ------------------------------------------------------------------ simulation starter + HUD
        GameObject simGo = new GameObject("Simulation");
        simGo.AddComponent<Starting>();
        simGo.AddComponent<TrafficDemoProbe>();
        TrafficDemoHud hud = simGo.AddComponent<TrafficDemoHud>();
        hud.signals = signals;
        hud.cameraRig = rig;

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, ScenePath);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        AssetDatabase.SaveAssets();
        Debug.Log("TRAFFIC_SCENE_BUILD_DONE roadTiles=" + roadCount + " lights=" + lightCount + " houses=" + buildingIndex + " trees=" + treeList.Count
            + " cars=" + carPrefabs.Length + " crossings=" + specs.Count + " trafficPaths=5 roadTop=" + roadTopY.ToString("F3"));
    }

    // ====================================================================== pedestrian crossing builders
    private static void BuildCrosswalkMarkings(Transform parent, float roadTopY, Material whiteMat, CrossingSpec spec)
    {
        float y = roadTopY + 0.012f;
        bool ews = Mathf.Abs(spec.mainDir.x) > 0.5f; // street runs along X
        Vector3 c = spec.center;
        Vector3 mainStop = c - spec.mainDir * 2.3f + spec.Right * LaneOffset;
        Vector3 oppStop = c + spec.mainDir * 2.3f - spec.Right * LaneOffset;
        string tag = spec.name;

        for (int k = 0; k < 6; k++)
        {
            if (ews)
                AddPrim(PrimitiveType.Cube, "Zebra_" + tag + "_" + k, parent, new Vector3(c.x, y, c.z - 2.5f + k), Vector3.zero, new Vector3(2.6f, 0.02f, 0.5f), whiteMat);
            else
                AddPrim(PrimitiveType.Cube, "Zebra_" + tag + "_" + k, parent, new Vector3(c.x - 2.5f + k, y, c.z), Vector3.zero, new Vector3(0.5f, 0.02f, 2.6f), whiteMat);
        }
        // stop bars for both travel directions (each spans the approach lane)
        if (ews)
        {
            AddPrim(PrimitiveType.Cube, "StopLine_" + tag + "_Main", parent, new Vector3(mainStop.x, y, mainStop.z), Vector3.zero, new Vector3(0.45f, 0.02f, 2.9f), whiteMat);
            AddPrim(PrimitiveType.Cube, "StopLine_" + tag + "_Opp", parent, new Vector3(oppStop.x, y, oppStop.z), Vector3.zero, new Vector3(0.45f, 0.02f, 2.9f), whiteMat);
        }
        else
        {
            AddPrim(PrimitiveType.Cube, "StopLine_" + tag + "_Main", parent, new Vector3(mainStop.x, y, mainStop.z), Vector3.zero, new Vector3(2.9f, 0.02f, 0.45f), whiteMat);
            AddPrim(PrimitiveType.Cube, "StopLine_" + tag + "_Opp", parent, new Vector3(oppStop.x, y, oppStop.z), Vector3.zero, new Vector3(2.9f, 0.02f, 0.45f), whiteMat);
        }
    }

    private static TrafficSignalController BuildSignalPole(CrossingSpec spec, float roadTopY)
    {
        Material metal = SaveMaterial("PoleMetal", new Color(0.17f, 0.19f, 0.21f), 0.65f, 0.48f);
        Material housing = SaveMaterial("SignalHousing", new Color(0.045f, 0.05f, 0.055f), 0.2f, 0.35f);
        Material lampMat = SaveMaterial("SignalLamp", new Color(0.95f, 0.95f, 0.95f), 0f, 0.3f);
        lampMat.EnableKeyword("_EMISSION");
        lampMat.SetColor("_EmissionColor", new Color(0.12f, 0.12f, 0.12f));
        lampMat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        EditorUtility.SetDirty(lampMat);
        Material btnHousing = SaveMaterial("ButtonHousing", new Color(0.95f, 0.70f, 0.10f), 0.1f, 0.35f);
        Material btnRed = SaveMaterial("ButtonRed", new Color(0.86f, 0.08f, 0.06f), 0.05f, 0.42f);
        btnRed.EnableKeyword("_EMISSION");
        btnRed.SetColor("_EmissionColor", new Color(0.25f, 0.02f, 0.015f));
        btnRed.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        EditorUtility.SetDirty(btnRed);

        Vector3 c = spec.center;
        Vector3 right = spec.Right;
        Vector3 mainStop = c - spec.mainDir * 2.3f + right * LaneOffset;
        Vector3 oppStop = c + spec.mainDir * 2.3f - right * LaneOffset;
        Vector3 basePos = c + spec.outward * 3.62f + spec.mainDir * 1.95f + Vector3.up * (roadTopY + 0.02f);

        GameObject root = new GameObject("CrosswalkSignal_" + spec.name);
        root.transform.position = basePos;
        // local +X = mainDir, local -X = toward the waiting pedestrian / crossing approach, local +Z = inward
        root.transform.rotation = Quaternion.LookRotation(-spec.outward, Vector3.up);
        TrafficSignalController sig = root.AddComponent<TrafficSignalController>();
        sig.displayName = spec.name;
        Transform t = root.transform;

        // stop lines (world space, y ignored)
        sig.stopLinePoints = new[]
        {
            new Vector3(mainStop.x, 0f, mainStop.z),
            new Vector3(oppStop.x, 0f, oppStop.z),
        };
        sig.stopLineBuffer = 0.5f;
        sig.stopDecel = 2.3f;
        sig.dilemmaDecel = 3.2f;
        // crosswalk conflict rectangle
        bool ews = Mathf.Abs(spec.mainDir.x) > 0.5f;
        if (ews)
        {
            sig.conflictMinX = c.x - 1.7f; sig.conflictMaxX = c.x + 1.7f;
            sig.conflictMinZ = c.z - CarriageHalf - 0.15f; sig.conflictMaxZ = c.z + CarriageHalf + 0.15f;
        }
        else
        {
            sig.conflictMinX = c.x - CarriageHalf - 0.15f; sig.conflictMaxX = c.x + CarriageHalf + 0.15f;
            sig.conflictMinZ = c.z - 1.7f; sig.conflictMaxZ = c.z + 1.7f;
        }

        // pole + base
        AddPrim(PrimitiveType.Cylinder, "Pole", t, new Vector3(0f, 2.3f, 0f), Vector3.zero, new Vector3(0.17f, 2.3f, 0.17f), metal);
        AddPrim(PrimitiveType.Cylinder, "PoleBase", t, new Vector3(0f, 0.11f, 0f), Vector3.zero, new Vector3(0.42f, 0.11f, 0.42f), metal);

        // double vehicle signal head: faces local -X (outer-ring approach) and local +X (block-loop approach)
        List<Renderer> reds = new List<Renderer>();
        List<Renderer> yellows = new List<Renderer>();
        List<Renderer> greens = new List<Renderer>();
        AddVehicleHead(t, "VehicleHead_Main", 3.86f, -1f, housing, lampMat, reds, yellows, greens);
        AddVehicleHead(t, "VehicleHead_Opp", 3.86f, 1f, housing, lampMat, reds, yellows, greens);

        // pedestrian signal head (same pole, lower, faces local -X toward the waiting area)
        GameObject pHead = new GameObject("PedestrianSignalHead");
        pHead.transform.SetParent(t, false);
        pHead.transform.localPosition = new Vector3(0f, 2.52f, 0f);
        AddPrim(PrimitiveType.Cube, "PedHousing", pHead.transform, new Vector3(-0.22f, 0f, 0f), Vector3.zero, new Vector3(0.30f, 0.74f, 0.36f), housing);
        Renderer pRed = AddPrim(PrimitiveType.Cylinder, "PedRedLamp", pHead.transform, new Vector3(-0.39f, 0.18f, 0f), new Vector3(0f, 0f, 90f), new Vector3(0.24f, 0.035f, 0.24f), lampMat).GetComponent<Renderer>();
        Renderer pGreen = AddPrim(PrimitiveType.Cylinder, "PedGreenLamp", pHead.transform, new Vector3(-0.39f, -0.18f, 0f), new Vector3(0f, 0f, 90f), new Vector3(0.24f, 0.035f, 0.24f), lampMat).GetComponent<Renderer>();
        AddPrim(PrimitiveType.Cube, "PedVisor", pHead.transform, new Vector3(-0.43f, 0.33f, 0f), Vector3.zero, new Vector3(0.13f, 0.025f, 0.30f), housing);

        // push button box (y ~ 1.12 m) on the -X side of the pole
        AddPrim(PrimitiveType.Cube, "ButtonBox", t, new Vector3(-0.15f, 1.12f, 0f), Vector3.zero, new Vector3(0.16f, 0.30f, 0.22f), btnHousing);
        AddPrim(PrimitiveType.Cube, "ButtonPlate", t, new Vector3(-0.245f, 1.12f, 0f), Vector3.zero, new Vector3(0.02f, 0.24f, 0.16f), housing);
        GameObject button = AddPrim(PrimitiveType.Cylinder, "PushButton", t, new Vector3(-0.275f, 1.12f, 0f), new Vector3(0f, 0f, 90f), new Vector3(0.16f, 0.032f, 0.16f), btnRed);
        Renderer led = AddPrim(PrimitiveType.Sphere, "ButtonLed", t, new Vector3(-0.18f, 1.305f, 0f), Vector3.zero, new Vector3(0.07f, 0.07f, 0.07f), lampMat).GetComponent<Renderer>();

        GameObject anchor = new GameObject("ButtonAnchor");
        anchor.transform.SetParent(t, false);
        anchor.transform.localPosition = new Vector3(-0.95f, 0.98f, 0.12f);

        // click target: generous sphere around the button (Default layer so raycasts hit it;
        // decorative primitives are on layer 2 "Ignore Raycast")
        GameObject hit = new GameObject("ButtonHit");
        hit.transform.SetParent(t, false);
        hit.transform.localPosition = new Vector3(-0.275f, 1.14f, 0f);
        hit.layer = 0;
        SphereCollider collider = hit.AddComponent<SphereCollider>();
        collider.radius = 0.42f;

        sig.vehicleRedLamps = reds.ToArray();
        sig.vehicleYellowLamps = yellows.ToArray();
        sig.vehicleGreenLamps = greens.ToArray();
        sig.pedestrianRedLamp = pRed;
        sig.pedestrianGreenLamp = pGreen;
        sig.buttonVisual = button.transform;
        sig.buttonPressOffset = new Vector3(0.04f, 0f, 0f);
        sig.buttonRenderer = button.GetComponent<Renderer>();
        sig.buttonLed = led;
        sig.buttonCollider = collider;
        sig.buttonAnchor = anchor.transform;
        return sig;
    }

    private static void AddVehicleHead(Transform pole, string name, float y, float sign, Material housing, Material lampMat,
        List<Renderer> reds, List<Renderer> yellows, List<Renderer> greens)
    {
        GameObject head = new GameObject(name);
        head.transform.SetParent(pole, false);
        head.transform.localPosition = new Vector3(0f, y, 0f);
        Transform h = head.transform;
        float s = sign; // -1 faces local -X, +1 faces local +X
        AddPrim(PrimitiveType.Cube, "Backplate", h, new Vector3(s * 0.05f, 0f, 0f), Vector3.zero, new Vector3(0.06f, 1.52f, 0.66f), housing);
        AddPrim(PrimitiveType.Cube, "Housing", h, new Vector3(s * 0.24f, 0f, 0f), Vector3.zero, new Vector3(0.34f, 1.24f, 0.44f), housing);
        reds.Add(AddPrim(PrimitiveType.Cylinder, "RedLamp", h, new Vector3(s * 0.42f, 0.40f, 0f), new Vector3(0f, 0f, 90f), new Vector3(0.27f, 0.035f, 0.27f), lampMat).GetComponent<Renderer>());
        yellows.Add(AddPrim(PrimitiveType.Cylinder, "YellowLamp", h, new Vector3(s * 0.42f, 0f, 0f), new Vector3(0f, 0f, 90f), new Vector3(0.27f, 0.035f, 0.27f), lampMat).GetComponent<Renderer>());
        greens.Add(AddPrim(PrimitiveType.Cylinder, "GreenLamp", h, new Vector3(s * 0.42f, -0.40f, 0f), new Vector3(0f, 0f, 90f), new Vector3(0.27f, 0.035f, 0.27f), lampMat).GetComponent<Renderer>());
        AddPrim(PrimitiveType.Cube, "VisorRed", h, new Vector3(s * 0.47f, 0.55f, 0f), Vector3.zero, new Vector3(0.16f, 0.025f, 0.36f), housing);
        AddPrim(PrimitiveType.Cube, "VisorYellow", h, new Vector3(s * 0.47f, 0.15f, 0f), Vector3.zero, new Vector3(0.16f, 0.025f, 0.36f), housing);
        AddPrim(PrimitiveType.Cube, "VisorGreen", h, new Vector3(s * 0.47f, -0.25f, 0f), Vector3.zero, new Vector3(0.16f, 0.025f, 0.36f), housing);
    }

    private static PersonAssets PreparePersonAssets()
    {
        ConfigurePersonTextures();
        AnimationClip walkClip = PreparePersonClip(PersonWalk, true);
        AnimationClip idleClip = PreparePersonClip(PersonIdle, true);
        PersonAssets pa = new PersonAssets();
        pa.controller = BuildPedestrianController(idleClip, walkClip);
        pa.body = BuildPersonMaterial("PersonBody", PersonDir + "Textures/m002_body_color.tga", PersonDir + "Textures/m002_body_normal.tga");
        pa.head = BuildPersonMaterial("PersonHead", PersonDir + "Textures/m002_head_color.tga", PersonDir + "Textures/m002_head_normal.tga");
        pa.hair = BuildPersonOpacityMaterial(PersonDir + "Textures/m002_opacity_color.tga");
        return pa;
    }

    private static PedestrianController BuildPedestrian(CrossingSpec spec, float roadTopY, PersonAssets pa)
    {
        // The pedestrian faces the road (-outward) while waiting, walks straight across the
        // crosswalk centre line, and ends on the far sidewalk still facing -outward (back to the road).
        float y = roadTopY + 0.02f;
        Vector3 c = spec.center;
        Vector3 waitPos = c + spec.outward * 3.66f; waitPos.y = y;
        Vector3[] waypoints =
        {
            WithY(c + spec.outward * 2.9f, y),
            WithY(c, y),
            WithY(c - spec.outward * 2.9f, y),
            WithY(c - spec.outward * 3.62f, y),
        };

        GameObject root = new GameObject("Pedestrian_" + spec.name);
        root.layer = 9;
        root.transform.position = waitPos;

        GameObject fbx = AssetDatabase.LoadAssetAtPath<GameObject>(PersonAvatar);
        if (fbx == null) { Debug.LogError("Missing person model " + PersonAvatar); return null; }
        GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
        model.name = "Model";
        model.transform.SetParent(root.transform, false);
        model.transform.localPosition = Vector3.zero;
        // The Rocketbox FBX already faces +Z, matching the root's forward direction.
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one;

        SkinnedMeshRenderer smr = model.GetComponentInChildren<SkinnedMeshRenderer>();
        if (smr != null)
        {
            Material[] src = smr.sharedMaterials;
            Material[] dst = new Material[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                string n = src[i] != null ? src[i].name.ToLowerInvariant() : "";
                if (n.Contains("body")) dst[i] = pa.body;
                else if (n.Contains("head")) dst[i] = pa.head;
                else dst[i] = pa.hair;
            }
            smr.sharedMaterials = dst;
        }

        foreach (Transform tr in model.GetComponentsInChildren<Transform>(true)) tr.gameObject.layer = 9;

        Animator anim = model.AddComponent<Animator>();
        anim.runtimeAnimatorController = pa.controller;
        anim.applyRootMotion = false;
        anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;

        PedestrianController pc = root.AddComponent<PedestrianController>();
        pc.waitPosition = waitPos;
        pc.waypoints = waypoints;
        pc.walkSpeed = 1.3f;
        pc.animator = anim;
        return pc;
    }

    private static Vector3 WithY(Vector3 v, float y) { v.y = y; return v; }

    private static bool NearAnyCrossing(Vector3 pos, List<CrossingSpec> specs, float radius)
    {
        float r2 = radius * radius;
        for (int i = 0; i < specs.Count; i++)
        {
            float dx = pos.x - specs[i].center.x, dz = pos.z - specs[i].center.z;
            if (dx * dx + dz * dz < r2) return true;
        }
        return false;
    }

    private static void ConfigurePersonTextures()
    {
        string[] files =
        {
            "m002_body_color.tga", "m002_body_normal.tga", "m002_body_specular.tga",
            "m002_head_color.tga", "m002_head_normal.tga", "m002_head_specular.tga", "m002_opacity_color.tga"
        };
        foreach (string f in files)
        {
            string path = PersonDir + "Textures/" + f;
            TextureImporter ti = AssetImporter.GetAtPath(path) as TextureImporter;
            if (ti == null) continue;
            bool normal = f.Contains("normal");
            bool dirty = false;
            if (normal && ti.textureType != TextureImporterType.NormalMap) { ti.textureType = TextureImporterType.NormalMap; dirty = true; }
            if (ti.maxTextureSize != 1024) { ti.maxTextureSize = 1024; dirty = true; }
            if (dirty) ti.SaveAndReimport();
        }
    }

    private static AnimationClip PreparePersonClip(string fbxPath, bool loop)
    {
        ModelImporter mi = AssetImporter.GetAtPath(fbxPath) as ModelImporter;
        if (mi == null) { Debug.LogError("No ModelImporter for " + fbxPath); return null; }

        bool needReimport = mi.clipAnimations.Length == 0;
        if (!needReimport)
        {
            foreach (ModelImporterClipAnimation c in mi.clipAnimations)
                if (c.loopTime != loop) needReimport = true;
        }
        if (needReimport)
        {
            ModelImporterClipAnimation[] clips = mi.clipAnimations.Length > 0 ? mi.clipAnimations : mi.defaultClipAnimations;
            foreach (ModelImporterClipAnimation c in clips)
            {
                c.loopTime = loop;
                c.loopPose = true;
                c.wrapMode = loop ? WrapMode.Loop : WrapMode.ClampForever;
            }
            mi.clipAnimations = clips;
            mi.SaveAndReimport();
        }

        foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(fbxPath))
        {
            AnimationClip clip = o as AnimationClip;
            if (clip != null && !clip.name.StartsWith("__preview__")) return clip;
        }
        Debug.LogError("No animation clip in " + fbxPath);
        return null;
    }

    private static AnimatorController BuildPedestrianController(AnimationClip idleClip, AnimationClip walkClip)
    {
        string path = "Assets/Animations/Pedestrian.controller";
        AssetDatabase.DeleteAsset(path);
        AnimatorController ctrl = AnimatorController.CreateAnimatorControllerAtPath(path);
        ctrl.AddParameter("Walking", AnimatorControllerParameterType.Bool);
        AnimatorStateMachine sm = ctrl.layers[0].stateMachine;

        AnimatorState idle = sm.AddState("Idle");
        idle.motion = idleClip;
        AnimatorState walk = sm.AddState("Walk");
        walk.motion = walkClip;
        sm.defaultState = idle;

        AnimatorStateTransition toWalk = idle.AddTransition(walk);
        toWalk.hasExitTime = false;
        toWalk.duration = 0.15f;
        toWalk.hasFixedDuration = true;
        toWalk.AddCondition(AnimatorConditionMode.If, 0f, "Walking");

        AnimatorStateTransition toIdle = walk.AddTransition(idle);
        toIdle.hasExitTime = false;
        toIdle.duration = 0.15f;
        toIdle.hasFixedDuration = true;
        toIdle.AddCondition(AnimatorConditionMode.IfNot, 0f, "Walking");

        EditorUtility.SetDirty(ctrl);
        return ctrl;
    }

    private static Material BuildPersonMaterial(string assetName, string colorTexPath, string normalTexPath)
    {
        Material m = SaveMaterial(assetName, Color.white, 0f, 0.22f);
        Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(colorTexPath);
        Texture2D nrm = AssetDatabase.LoadAssetAtPath<Texture2D>(normalTexPath);
        if (tex != null) m.SetTexture("_MainTex", tex);
        if (nrm != null)
        {
            m.SetTexture("_BumpMap", nrm);
            m.EnableKeyword("_NORMALMAP");
        }
        EditorUtility.SetDirty(m);
        return m;
    }

    private static Material BuildPersonOpacityMaterial(string opacityTexPath)
    {
        Material m = SaveMaterial("PersonHairOpacity", Color.white, 0f, 0.2f);
        Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(opacityTexPath);
        if (tex != null) m.SetTexture("_MainTex", tex);
        m.SetFloat("_Mode", 1f);
        m.SetOverrideTag("RenderType", "TransparentCutout");
        m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
        m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
        m.SetInt("_ZWrite", 1);
        m.EnableKeyword("_ALPHATEST_ON");
        m.DisableKeyword("_ALPHABLEND_ON");
        m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
        m.SetFloat("_Cutoff", 0.35f);
        m.renderQueue = 2450;
        EditorUtility.SetDirty(m);
        return m;
    }

    // ====================================================================== traffic loops
    private static void BuildLoopPath(string name, List<Vector3> pts, GameObject[] carPrefabs, int carCount, float speed, float distanceToCar)
    {
        GameObject pathGo = new GameObject(name);
        pathGo.tag = "TrafficLines";
        GameObject pointsRoot = new GameObject("points");
        pointsRoot.transform.SetParent(pathGo.transform, false);
        for (int i = 0; i < pts.Count; i++)
        {
            GameObject p = new GameObject("p" + i);
            p.transform.SetParent(pointsRoot.transform, false);
            p.transform.position = pts[i];
        }
        CarWalkPath path = pathGo.AddComponent<CarWalkPath>();
        PathPointLoader loader = pathGo.AddComponent<PathPointLoader>();
        loader.pointsRoot = pointsRoot.transform;
        path.loopPath = true;
        path.numberOfWays = 1;
        path.lineSpacing = 3.4f;
        path.direction = WalkPath.EnumDir.Forward;
        path.walkingPrefabs = carPrefabs;
        path.moveSpeed = speed;
        path.distanceToCar = distanceToCar;
        path.distanceToSemaphore = 10f;
        path.nextPointThreshold = 3f;
        path.maxAngleToMoveBreak = 8f;
        path.OsamaCarsCount = carCount;
        path.highToSpawn = 1f;
    }

    // Outer ring clockwise loop, shifted to its right-hand lane (edges at +/-33.5, corner radius 7.5).
    private static List<Vector3> BuildOuterLoopPoints(float y)
    {
        List<Vector3> pts = new List<Vector3>();
        const float e = 33.5f;          // lane centre line
        const float r = 7.5f;
        float straightEnd = e - r;      // corner arc centre (26)
        AddLine(pts, new Vector2(-straightEnd, -e), new Vector2(straightEnd, -e), 3f, y);       // bottom, heading +X
        AddArc(pts, new Vector2(straightEnd, -straightEnd), r, -90f, 90f, 6, y);
        AddLine(pts, new Vector2(e, -straightEnd), new Vector2(e, straightEnd), 3f, y);         // right, heading +Z
        AddArc(pts, new Vector2(straightEnd, straightEnd), r, 0f, 90f, 6, y);
        AddLine(pts, new Vector2(straightEnd, e), new Vector2(-straightEnd, e), 3f, y);         // top, heading -X
        AddArc(pts, new Vector2(-straightEnd, straightEnd), r, 90f, 90f, 6, y);
        AddLine(pts, new Vector2(-e, straightEnd), new Vector2(-e, -straightEnd), 3f, y);       // left, heading -Z
        AddArc(pts, new Vector2(-straightEnd, -straightEnd), r, 180f, 90f, 6, y);
        return pts;
    }

    // Clockwise loop around one block, driven in its right-hand lane: edges inset 1.5 m from the
    // street centre lines, right-turn corner radius 5 m. Every straight ends exactly at its arc's
    // tangent point (lane corner minus r) so the polyline is continuous; the arc points fill the
    // corner (the arc's end point is the next straight's start, so it is not duplicated).
    private static List<Vector3> BuildBlockLoopPoints(float xL, float zB, float y)
    {
        List<Vector3> pts = new List<Vector3>();
        float xR = xL + 32f, zT = zB + 32f;
        const float r = 5f;
        const float inset = LaneOffset;      // 1.5
        float xl = xL + inset, xr = xR - inset, zb = zB + inset, zt = zT - inset;
        float cOff = inset + r;              // corner arc centres are 6.5 m from both centre lines
        Vector2 cBL = new Vector2(xL + cOff, zB + cOff);
        Vector2 cBR = new Vector2(xR - cOff, zB + cOff);
        Vector2 cTR = new Vector2(xR - cOff, zT - cOff);
        Vector2 cTL = new Vector2(xL + cOff, zT - cOff);

        AddLine(pts, new Vector2(cBR.x, zb), new Vector2(cBL.x, zb), 3f, y);    // bottom, heading -X
        AddArc(pts, cBL, r, -90f, -90f, 6, y);                                  // bottom-left right turn
        AddLine(pts, new Vector2(xl, cBL.y), new Vector2(xl, cTL.y), 3f, y);    // left, heading +Z
        AddArc(pts, cTL, r, 180f, -90f, 6, y);                                  // top-left right turn
        AddLine(pts, new Vector2(cTL.x, zt), new Vector2(cTR.x, zt), 3f, y);    // top, heading +X
        AddArc(pts, cTR, r, 90f, -90f, 6, y);                                   // top-right right turn
        AddLine(pts, new Vector2(xr, cTR.y), new Vector2(xr, cBR.y), 3f, y);    // right, heading -Z
        AddArc(pts, cBR, r, 0f, -90f, 6, y);                                    // bottom-right right turn
        return pts;
    }

    // ====================================================================== loop point helpers
    private static void AddLine(List<Vector3> pts, Vector2 from, Vector2 to, float step, float y)
    {
        float len = Vector2.Distance(from, to);
        int steps = Mathf.Max(1, Mathf.RoundToInt(len / step));
        for (int i = 0; i < steps; i++)
        {
            Vector2 p = Vector2.Lerp(from, to, i / (float)steps);
            pts.Add(new Vector3(p.x, y, p.y));
        }
    }

    private static void AddArc(List<Vector3> pts, Vector2 center, float radius, float startDeg, float sweepDeg, int steps, float y)
    {
        for (int i = 0; i < steps; i++)
        {
            float a = (startDeg + sweepDeg * i / (float)steps) * Mathf.Deg2Rad;
            pts.Add(new Vector3(center.x + Mathf.Cos(a) * radius, y, center.y + Mathf.Sin(a) * radius));
        }
    }

    private static float CellX(int i) { return -Half + S * i; }
    private static float CellZ(int j) { return -Half + S * j; }

    // ====================================================================== car prefab builder
    private static GameObject BuildCarPrefab(string fbxPath, string prefabName, float scale)
    {
        GameObject fbx = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
        if (fbx == null) { Debug.LogError("Missing model " + fbxPath); return null; }

        GameObject root = new GameObject(prefabName);
        root.tag = "Car";

        GameObject model = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
        model.name = "Model";
        model.transform.SetParent(root.transform, false);
        model.transform.localPosition = Vector3.zero;
        model.transform.localRotation = Quaternion.identity;
        model.transform.localScale = Vector3.one * scale;

        Transform body = null;
        Transform fl = null, fr = null, bl = null, br = null;
        foreach (Renderer r in model.GetComponentsInChildren<Renderer>())
        {
            string n = r.gameObject.name.ToLowerInvariant();
            if (n == "body") body = r.transform;
            else if (n == "wheel-front-left") fl = r.transform;
            else if (n == "wheel-front-right") fr = r.transform;
            else if (n == "wheel-back-left") bl = r.transform;
            else if (n == "wheel-back-right") br = r.transform;
        }
        if (body == null || fl == null || fr == null || bl == null || br == null)
        {
            Debug.LogError("Unexpected car hierarchy in " + fbxPath);
            return null;
        }

        Bounds bodyBounds = body.GetComponent<Renderer>().bounds;

        Transform[] wheelSources = { fl, fr, bl, br };
        string[] wheelNames = { "FrontLeft", "FrontRight", "BackLeft", "BackRight" };
        WheelCollider[] colliders = new WheelCollider[4];
        Transform[] pivots = new Transform[4];

        for (int i = 0; i < 4; i++)
        {
            Renderer wr = wheelSources[i].GetComponent<Renderer>();
            Bounds wb = wr.bounds;
            Vector3 wheelCenter = wb.center;
            float radius = wb.extents.y;

            GameObject anchor = new GameObject("WheelCollider_" + wheelNames[i]);
            anchor.transform.SetParent(root.transform, false);
            anchor.transform.position = wheelCenter;
            anchor.transform.rotation = Quaternion.identity;

            WheelCollider col = anchor.AddComponent<WheelCollider>();
            col.radius = radius;
            col.suspensionDistance = 0.12f;
            col.mass = 20f;
            col.wheelDampingRate = 0.25f;
            col.suspensionSpring = new JointSpring { spring = 45000f, damper = 3500f, targetPosition = 0.5f };

            GameObject visual = new GameObject("WheelMesh_" + wheelNames[i]);
            visual.transform.SetParent(root.transform, false);
            visual.transform.position = wheelCenter;
            visual.transform.rotation = Quaternion.identity;
            wheelSources[i].SetParent(visual.transform, true);

            colliders[i] = col;
            pivots[i] = visual.transform;
        }

        BoxCollider box = root.AddComponent<BoxCollider>();
        box.center = bodyBounds.center;
        box.size = new Vector3(bodyBounds.size.x * 0.98f, bodyBounds.size.y * 0.95f, bodyBounds.size.z * 0.98f);

        Rigidbody rb = root.AddComponent<Rigidbody>();
        rb.mass = 1300f;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.Continuous;

        CarWheels wheels = root.AddComponent<CarWheels>();
        wheels.WheelColliders = colliders;
        wheels.tireMeshes = pivots;
        wheels.useCustomCenterOfMass = true;
        wheels.centerOfMassOffset = new Vector3(0f, bodyBounds.center.y * 0.55f, 0f);

        root.AddComponent<CarMove>();

        foreach (Transform tr in root.GetComponentsInChildren<Transform>(true)) tr.gameObject.layer = 8;

        string path = "Assets/Prefabs/Cars/" + prefabName + ".prefab";
        GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path);
        Object.DestroyImmediate(root);
        return prefab;
    }

    // ====================================================================== scenery helper
    private static GameObject PlaceModel(string fbxPath, string name, Transform parent, Vector3 position, float yaw, Vector3 scale)
    {
        GameObject fbx = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
        if (fbx == null) { Debug.LogError("Missing model " + fbxPath); return null; }
        GameObject inst = (GameObject)PrefabUtility.InstantiatePrefab(fbx);

        Bounds b = CombinedBounds(inst);
        inst.transform.position = new Vector3(-b.center.x, -b.min.y, -b.center.z);

        GameObject wrapper = new GameObject(name);
        wrapper.transform.SetParent(parent, false);
        wrapper.transform.localPosition = position;
        wrapper.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        wrapper.transform.localScale = scale;

        inst.transform.SetParent(wrapper.transform, false);
        inst.transform.localPosition = Vector3.zero;
        inst.transform.localRotation = Quaternion.identity;
        inst.transform.localScale = Vector3.one;
        return wrapper;
    }

    private static Bounds CombinedBounds(GameObject go)
    {
        Renderer[] rs = go.GetComponentsInChildren<Renderer>();
        Bounds b = rs[0].bounds;
        for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
        return b;
    }

    // ====================================================================== material & primitive helpers
    private static Material SaveMaterial(string name, Color color, float metallic, float smoothness)
    {
        string path = "Assets/Materials/" + name + ".mat";
        Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m == null)
        {
            m = new Material(Shader.Find("Standard"));
            AssetDatabase.CreateAsset(m, path);
        }
        else
        {
            m.shader = Shader.Find("Standard");
        }
        m.color = color;
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Glossiness", smoothness);
        m.DisableKeyword("_EMISSION");
        m.SetColor("_EmissionColor", Color.black);
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        EditorUtility.SetDirty(m);
        return m;
    }

    private static GameObject AddPrim(PrimitiveType type, string name, Transform parent, Vector3 localPos, Vector3 localEuler, Vector3 localScale, Material mat)
    {
        GameObject go = GameObject.CreatePrimitive(type);
        go.name = name;
        go.layer = 2; // Ignore Raycast: only the ButtonHit sphere should be clickable
        go.transform.SetParent(parent, false);
        go.transform.localPosition = localPos;
        go.transform.localRotation = Quaternion.Euler(localEuler);
        go.transform.localScale = localScale;
        Renderer r = go.GetComponent<Renderer>();
        if (r != null && mat != null) r.sharedMaterial = mat;
        Collider c = go.GetComponent<Collider>();
        if (c != null) Object.DestroyImmediate(c);
        return go;
    }

    // ====================================================================== tags & layers
    private static void EnsureTag(string tag)
    {
        Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
        if (assets == null || assets.Length == 0) return;
        SerializedObject so = new SerializedObject(assets[0]);
        SerializedProperty tags = so.FindProperty("tags");
        for (int i = 0; i < tags.arraySize; i++)
            if (tags.GetArrayElementAtIndex(i).stringValue == tag) return;
        tags.InsertArrayElementAtIndex(tags.arraySize);
        tags.GetArrayElementAtIndex(tags.arraySize - 1).stringValue = tag;
        so.ApplyModifiedPropertiesWithoutUndo();
    }

    private static void EnsureLayer(int index, string layerName)
    {
        Object[] assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset");
        if (assets == null || assets.Length == 0) return;
        SerializedObject so = new SerializedObject(assets[0]);
        SerializedProperty layers = so.FindProperty("layers");
        if (layers == null || index >= layers.arraySize) return;
        SerializedProperty element = layers.GetArrayElementAtIndex(index);
        if (element.stringValue != layerName)
        {
            element.stringValue = layerName;
            so.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    // ====================================================================== preview & build
    // One-shot rebuild used by the CLI: regenerate the scene, then build the Windows player.
    public static void BuildAll()
    {
        Build();
        BuildWindowsPlayer();
    }

    public static void BuildAndPreview()
    {
        Build();
        RenderPreview();
    }

    public static void BuildWindowsPlayer()
    {
        Directory.CreateDirectory("Builds");
        BuildPlayerOptions options = new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            locationPathName = "Builds/TrafficDemo.exe",
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        };
        UnityEditor.Build.Reporting.BuildReport report = BuildPipeline.BuildPlayer(options);
        Debug.Log("BUILD_RESULT " + report.summary.result + " errors=" + report.summary.totalErrors + " size=" + report.summary.totalSize);
    }

    public static void RenderPreview()
    {
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        string outPath = "E:/Users/HP/Documents/GitHub/Traffic-system-simulation/.workbuddy/logs/preview_editor.png";
        RenderToFile(outPath, 1280, 720);
        Debug.Log("PREVIEW_DONE " + outPath);
    }

    private static void RenderToFile(string file, int w, int h)
    {
        Camera cam = Camera.main;
        RenderTexture rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
        RenderTexture prev = cam.targetTexture;
        cam.targetTexture = rt;
        cam.Render();
        RenderTexture.active = rt;
        Texture2D tex = new Texture2D(w, h, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        cam.targetTexture = prev;
        RenderTexture.active = null;
        File.WriteAllBytes(file, tex.EncodeToPNG());
        Object.DestroyImmediate(tex);
        Object.DestroyImmediate(rt);
    }
}
