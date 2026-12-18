using System.Collections.Generic;
using UnityEngine;

public enum TrafficPhase
{
    VehicleGreen,       // 车行绿灯（默认状态）
    VehicleYellow,      // 车行黄灯
    AllRedBeforeWalk,   // 全红清空（等斑马线上的车辆驶离冲突区）
    PedestrianWalk,     // 行人绿灯
    PedestrianFlash,    // 行人绿灯闪烁，不再进入新的行人
    AllRedBeforeVehicle // 全红，准备恢复车行绿灯
}

// 一个行人过街路口：按钮 + 双向车行信号灯 + 行人信号灯 + 完整配时状态机。
// 配时链路：
//   车行绿 --(按下按钮，保持 holdGreenAfterRequest 秒后)--> 黄 --(yellowTime)--> 全红 --(allRedBeforeWalk + 冲突区清空)-->
//   行人绿 --(行人走到对面 + 缓冲)--> 行人绿闪 --(walkFlashTime)--> 全红 --(allRedBeforeVehicle)--> 车行绿
//
// 车辆侧通过 StopSpeedLimit() 得到“距离停止线越近、允许速度越低”的停车曲线 v = sqrt(2 a d)；
// 是否在黄灯时“决定通过”（两难区）由 CarAIController 在灯色变化瞬间一次性锁定。
// 场景里可以有多个信号灯：每个 CarAIController 会找出自己路径上经过的停止线（stopLinePoints）。
[DisallowMultipleComponent]
public class TrafficSignalController : MonoBehaviour
{
    /// <summary>场景中所有过街路口信号灯（南/东/北/西口）。</summary>
    public static readonly List<TrafficSignalController> All = new List<TrafficSignalController>();

    [Header("显示名")]
    public string displayName = "南口";

    [Header("停止线（世界坐标，可多条：双向街道每个方向一条）")]
    public Vector3[] stopLinePoints = new Vector3[0];
    public float stopLineBuffer = 0.5f;   // 车头与停止线之间的保持间距（米）
    public float stopDecel = 2.3f;        // 停车规划减速度（m/s^2）
    public float dilemmaDecel = 3.2f;     // 黄灯起亮瞬间：要在停止线前停下所需减速度超过该值 → 车辆继续通过
    public float approachRange = 70f;     // 超过这个路径距离的车辆不受信号约束

    [Header("行人冲突区（世界坐标 XZ 矩形，斑马线及前后余量）")]
    public float conflictMinX = 24.2f;
    public float conflictMaxX = 27.4f;
    public float conflictMinZ = -35.35f;
    public float conflictMaxZ = -28.7f;
    public float maxAllRedExtension = 4f; // 冲突区仍被占用的最长额外清空等待（秒）

    [Header("信号配时（秒）")]
    public float holdGreenAfterRequest = 2.0f;
    public float yellowTime = 2.2f;
    public float allRedBeforeWalk = 0.8f;
    public float walkFlashTime = 2.2f;
    public float allRedBeforeVehicle = 0.5f;
    public float pedestrianStartDelay = 0.6f;
    public float pedestrianClearanceBuffer = 1.6f;
    public float walkFlashRate = 3f;      // 绿闪频率（Hz）

    [Header("场景引用")]
    public PedestrianController pedestrian;
    public Transform buttonVisual;
    public Vector3 buttonPressOffset = new Vector3(0.035f, 0f, 0f);
    public Renderer buttonRenderer;
    public Renderer buttonLed;
    public Collider buttonCollider;
    public Transform buttonAnchor;
    public Renderer[] vehicleRedLamps = new Renderer[0];
    public Renderer[] vehicleYellowLamps = new Renderer[0];
    public Renderer[] vehicleGreenLamps = new Renderer[0];
    public Renderer pedestrianRedLamp;
    public Renderer pedestrianGreenLamp;

    // ------------------------------------------------------------------ read-only state (HUD / tests)
    public TrafficPhase Phase { get; private set; }
    public float PhaseTimer { get; private set; }
    public float PhaseDuration { get; private set; }
    public float GreenElapsed { get; private set; }
    public float WalkDuration { get; private set; }
    public bool RequestPending { get; private set; }
    public bool PedestrianServed { get; private set; }
    public int PressCount { get; private set; }
    public bool ButtonHovered { get; private set; }
    public string LastMessage { get; private set; }
    public bool CarsMustStop { get { return Phase != TrafficPhase.VehicleGreen; } }
    /// <summary>斑马线冲突区内是否还有车辆（车辆检测线圈的简化模拟）。</summary>
    public bool CrosswalkOccupied { get; private set; }

    /// <summary>当前阶段剩余秒数；车行绿灯无请求时为 -1。</summary>
    public float TimeLeftInPhase
    {
        get
        {
            if (Phase == TrafficPhase.VehicleGreen)
                return RequestPending ? Mathf.Max(0f, holdGreenAfterRequest - GreenElapsed) : -1f;
            return Mathf.Max(0f, PhaseDuration - PhaseTimer);
        }
    }

    /// <summary>一行式状态（HUD 列表用）。</summary>
    public string ShortState
    {
        get
        {
            switch (Phase)
            {
                case TrafficPhase.VehicleGreen:
                    if (RequestPending) return "车绿保持·请求已受理";
                    if (PedestrianServed) return "行人已通过·车行绿灯";
                    return "车行绿灯·行人等待";
                case TrafficPhase.VehicleYellow: return "车行黄灯";
                case TrafficPhase.AllRedBeforeWalk: return "全红清空";
                case TrafficPhase.PedestrianWalk: return "行人绿灯通行";
                case TrafficPhase.PedestrianFlash: return "行人绿闪";
                case TrafficPhase.AllRedBeforeVehicle: return "全红恢复车行";
            }
            return "";
        }
    }

    // ------------------------------------------------------------------ private visuals
    private static readonly Color RedOn = new Color(1.00f, 0.10f, 0.06f);
    private static readonly Color YellowOn = new Color(1.00f, 0.62f, 0.03f);
    private static readonly Color GreenOn = new Color(0.08f, 0.92f, 0.30f);
    private static readonly Color ButtonRed = new Color(0.86f, 0.08f, 0.06f);

    private Material[] vehicleRedMats, vehicleYellowMats, vehicleGreenMats;
    private Material pedRedMat, pedGreenMat, buttonMat, ledMat;
    private Color buttonBaseColor = ButtonRed;
    private Vector3 buttonRestLocalPos;
    private float pressAnim;
    private Camera cachedCamera;

    // ------------------------------------------------------------------ lifecycle
    private void Awake()
    {
        if (!All.Contains(this)) All.Add(this);
        Physics.IgnoreLayerCollision(8, 9, true); // 车与人不做物理碰撞，避免把人撞飞

        if (buttonVisual != null) buttonRestLocalPos = buttonVisual.localPosition;

        vehicleRedMats = MakeLampMaterials(vehicleRedLamps);
        vehicleYellowMats = MakeLampMaterials(vehicleYellowLamps);
        vehicleGreenMats = MakeLampMaterials(vehicleGreenLamps);
        pedRedMat = MakeLampMaterial(pedestrianRedLamp);
        pedGreenMat = MakeLampMaterial(pedestrianGreenLamp);

        if (buttonRenderer != null)
        {
            buttonMat = buttonRenderer.material;
            buttonBaseColor = buttonMat.HasProperty("_Color") ? buttonMat.GetColor("_Color") : ButtonRed;
        }
        if (buttonLed != null) ledMat = MakeLampMaterial(buttonLed);

        Phase = TrafficPhase.VehicleGreen;
        PhaseTimer = 0f;
        GreenElapsed = 0f;
        PhaseDuration = -1f;
        UpdateLamps();
    }

    private void OnDestroy()
    {
        All.Remove(this);
    }

    private void Update()
    {
        float dt = Time.deltaTime;

        HandleButtonClick();
        AdvancePhase(dt);
        UpdateButtonVisual(dt);
    }

    // ------------------------------------------------------------------ input (3D button only; hotkeys are in TrafficDemoHud)
    private void HandleButtonClick()
    {
        if (cachedCamera == null) cachedCamera = Camera.main;
        ButtonHovered = false;

        if (cachedCamera != null && buttonCollider != null)
        {
            Ray ray = cachedCamera.ScreenPointToRay(Input.mousePosition);
            RaycastHit hit;
            if (Physics.Raycast(ray, out hit, 300f) && hit.collider == buttonCollider)
            {
                ButtonHovered = true;
                if (Input.GetMouseButtonDown(0)) RequestCrossing();
            }
        }
    }

    /// <summary>行人按下过街按钮（也可由 HUD / 测试脚本调用）。</summary>
    public bool RequestCrossing()
    {
        if (Phase == TrafficPhase.VehicleGreen)
        {
            if (PedestrianServed)
            {
                LastMessage = "行人已通过，按 R 重置本路口";
                return false;
            }
            if (RequestPending)
            {
                LastMessage = "已发出请求，请等候车辆停止";
                return false;
            }
            if (pedestrian != null && !pedestrian.IsWaiting)
            {
                LastMessage = "行人不在等待区";
                return false;
            }
            RequestPending = true;
            PressCount++;
            pressAnim = 0.28f;
            LastMessage = "已按下按钮：等待车辆停车让行";
            return true;
        }
        if (Phase == TrafficPhase.VehicleYellow || Phase == TrafficPhase.AllRedBeforeWalk)
        {
            LastMessage = "请求已受理，车辆正在停车";
            return false;
        }
        if (Phase == TrafficPhase.PedestrianWalk || Phase == TrafficPhase.PedestrianFlash)
        {
            LastMessage = "行人正在通行，请稍候";
            return false;
        }
        LastMessage = "车辆正在恢复通行，请稍候";
        return false;
    }

    /// <summary>重置本路口：行人回到起点，信号恢复为车行绿灯（车辆不需要重置）。</summary>
    public void ResetDemo()
    {
        RequestPending = false;
        PedestrianServed = false;
        PressCount = 0;
        LastMessage = "";
        pressAnim = 0f;
        if (buttonVisual != null) buttonVisual.localPosition = buttonRestLocalPos;
        if (pedestrian != null) pedestrian.ResetToStart();
        EnterPhase(TrafficPhase.VehicleGreen);
    }

    public static void ResetAll()
    {
        for (int i = 0; i < All.Count; i++) if (All[i] != null) All[i].ResetDemo();
    }

    // ------------------------------------------------------------------ phase machine
    private void AdvancePhase(float dt)
    {
        PhaseTimer += dt;
        CrosswalkOccupied = IsCrosswalkOccupied();

        switch (Phase)
        {
            case TrafficPhase.VehicleGreen:
                GreenElapsed += dt;
                if (RequestPending && GreenElapsed >= holdGreenAfterRequest)
                    EnterPhase(TrafficPhase.VehicleYellow);
                break;

            case TrafficPhase.VehicleYellow:
                if (PhaseTimer >= yellowTime) EnterPhase(TrafficPhase.AllRedBeforeWalk);
                break;

            case TrafficPhase.AllRedBeforeWalk:
                // 全红至少保持 allRedBeforeWalk 秒；如果还有车压在斑马线上（例如黄灯时跟着慢车
                // 通过、或正在转弯），继续等它驶离冲突区再放行行人（最长 maxAllRedExtension 秒）。
                if (PhaseTimer >= allRedBeforeWalk &&
                    (!CrosswalkOccupied || PhaseTimer >= allRedBeforeWalk + maxAllRedExtension))
                    EnterPhase(TrafficPhase.PedestrianWalk);
                break;

            case TrafficPhase.PedestrianWalk:
                if (PhaseTimer >= PhaseDuration)
                {
                    // 安全兜底：行人还没走到对面，就自动延长行人绿灯（按 0.5 s 步进）
                    if (pedestrian != null && !pedestrian.HasArrived)
                    {
                        PhaseDuration += 0.5f;
                        WalkDuration = PhaseDuration;
                    }
                    else
                    {
                        EnterPhase(TrafficPhase.PedestrianFlash);
                    }
                }
                break;

            case TrafficPhase.PedestrianFlash:
                if (PhaseTimer >= walkFlashTime) EnterPhase(TrafficPhase.AllRedBeforeVehicle);
                break;

            case TrafficPhase.AllRedBeforeVehicle:
                if (PhaseTimer >= allRedBeforeVehicle) EnterPhase(TrafficPhase.VehicleGreen);
                break;
        }

        UpdateLamps();
    }

    private void EnterPhase(TrafficPhase next)
    {
        Phase = next;
        PhaseTimer = 0f;

        switch (next)
        {
            case TrafficPhase.VehicleGreen:
                GreenElapsed = 0f;
                PhaseDuration = -1f;
                break;

            case TrafficPhase.VehicleYellow:
                PhaseDuration = yellowTime;
                break;

            case TrafficPhase.AllRedBeforeWalk:
                PhaseDuration = allRedBeforeWalk;
                break;

            case TrafficPhase.PedestrianWalk:
                float crossing = pedestrian != null ? pedestrian.CrossingDistance : 7.4f;
                float speed = pedestrian != null ? Mathf.Max(0.3f, pedestrian.WalkSpeed) : 1.3f;
                WalkDuration = pedestrianStartDelay + crossing / speed + pedestrianClearanceBuffer;
                PhaseDuration = WalkDuration;
                RequestPending = false;
                PedestrianServed = true;
                LastMessage = "行人绿灯：车辆停车让行，行人通过";
                if (pedestrian != null) pedestrian.StartCrossing();
                break;

            case TrafficPhase.PedestrianFlash:
                PhaseDuration = walkFlashTime;
                break;

            case TrafficPhase.AllRedBeforeVehicle:
                PhaseDuration = allRedBeforeVehicle;
                break;
        }

        UpdateLamps();
    }

    // 用车辆足迹（沿车长 5 个采样点 × 车宽 3 个采样点）判断是否仍与斑马线冲突区重叠。
    private bool IsCrosswalkOccupied()
    {
        CarAIController[] cars = FindObjectsByType<CarAIController>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
        for (int k = 0; k < cars.Length; k++)
        {
            CarAIController c = cars[k];
            if (c == null) continue;
            Vector3 p = c.transform.position;
            Vector3 f = c.transform.forward;
            f.y = 0f;
            if (f.sqrMagnitude < 0.01f) continue;
            f.Normalize();
            Vector3 r = new Vector3(f.z, 0f, -f.x);
            BoxCollider bc = c.GetComponent<BoxCollider>();
            float halfLen = bc != null ? bc.size.z * 0.5f : 1.85f;
            float halfWid = 0.85f;
            for (int i = -2; i <= 2; i++)
            {
                for (int j = -1; j <= 1; j++)
                {
                    Vector3 s = p + f * (halfLen * i / 2f) + r * (halfWid * j);
                    if (s.x >= conflictMinX && s.x <= conflictMaxX && s.z >= conflictMinZ && s.z <= conflictMaxZ)
                        return true;
                }
            }
        }
        return false;
    }

    // ------------------------------------------------------------------ car stop planning
    /// <summary>
    /// 停车曲线：在车辆已经决定停车后调用。返回当前允许速度上限（到停止线为 0），
    /// 即 v ≤ sqrt(2 * stopDecel * 可用距离)。是否“决定通过”由 CarAIController 在灯色
    /// 变化的瞬间根据 dilemmaDecel 一次性锁定，避免车辆接近停止线时在“停/走”之间抖动。
    /// </summary>
    public float StopSpeedLimit(float distanceCentreToStopLine, float carHalfLength)
    {
        if (Phase == TrafficPhase.VehicleGreen) return float.PositiveInfinity;
        if (distanceCentreToStopLine > approachRange) return float.PositiveInfinity;

        float avail = distanceCentreToStopLine - carHalfLength - stopLineBuffer;
        if (avail <= 0.08f) return 0f;
        return Mathf.Sqrt(2f * stopDecel * avail);
    }

    // ------------------------------------------------------------------ visuals
    private Material[] MakeLampMaterials(Renderer[] renderers)
    {
        if (renderers == null) return new Material[0];
        Material[] mats = new Material[renderers.Length];
        for (int i = 0; i < renderers.Length; i++) mats[i] = MakeLampMaterial(renderers[i]);
        return mats;
    }

    private Material MakeLampMaterial(Renderer r)
    {
        if (r == null) return null;
        Material m = new Material(r.sharedMaterial);
        m.EnableKeyword("_EMISSION");
        r.material = m;
        return m;
    }

    private static void SetLamp(Material m, Color onColor, bool on)
    {
        if (m == null) return;
        Color baseColor = on ? onColor : Color.Lerp(onColor, new Color(0.05f, 0.05f, 0.05f), 0.86f);
        if (m.HasProperty("_Color")) m.SetColor("_Color", baseColor);
        if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", on ? onColor * 1.25f : onColor * 0.015f);
    }

    private static void SetLamps(Material[] mats, Color onColor, bool on)
    {
        if (mats == null) return;
        for (int i = 0; i < mats.Length; i++) SetLamp(mats[i], onColor, on);
    }

    private void UpdateLamps()
    {
        bool vRed = false, vYellow = false, vGreen = false;
        bool pRed = false, pGreen = false;

        switch (Phase)
        {
            case TrafficPhase.VehicleGreen:
                vGreen = true; pRed = true;
                break;
            case TrafficPhase.VehicleYellow:
                vYellow = true; pRed = true;
                break;
            case TrafficPhase.AllRedBeforeWalk:
                vRed = true; pRed = true;
                break;
            case TrafficPhase.PedestrianWalk:
                vRed = true; pGreen = true;
                break;
            case TrafficPhase.PedestrianFlash:
                vRed = true;
                pGreen = Mathf.FloorToInt(PhaseTimer * walkFlashRate * 2f) % 2 == 0;
                break;
            case TrafficPhase.AllRedBeforeVehicle:
                vRed = true; pRed = true;
                break;
        }

        SetLamps(vehicleRedMats, RedOn, vRed);
        SetLamps(vehicleYellowMats, YellowOn, vYellow);
        SetLamps(vehicleGreenMats, GreenOn, vGreen);
        SetLamp(pedRedMat, RedOn, pRed);
        SetLamp(pedGreenMat, GreenOn, pGreen);
    }

    private void UpdateButtonVisual(float dt)
    {
        // 按下时按钮向内缩一下
        if (buttonVisual != null)
        {
            if (pressAnim > 0f)
            {
                pressAnim -= dt;
                float k = Mathf.Clamp01(pressAnim / 0.28f);
                float dip = Mathf.Sin(k * Mathf.PI);
                buttonVisual.localPosition = buttonRestLocalPos + buttonPressOffset * dip;
                if (pressAnim <= 0f) buttonVisual.localPosition = buttonRestLocalPos;
            }
        }

        // 按钮 + 指示灯发光状态
        if (buttonMat != null)
        {
            Color emission;
            float strength;
            if (Phase == TrafficPhase.PedestrianWalk)
            {
                emission = GreenOn; strength = 0.9f;
            }
            else if (Phase == TrafficPhase.PedestrianFlash)
            {
                emission = GreenOn; strength = Mathf.FloorToInt(PhaseTimer * walkFlashRate * 2f) % 2 == 0 ? 0.8f : 0.08f;
            }
            else if (RequestPending)
            {
                emission = YellowOn; strength = Mathf.FloorToInt(Time.time * 2.5f) % 2 == 0 ? 0.95f : 0.12f;
            }
            else if (PedestrianServed)
            {
                emission = GreenOn; strength = 0.18f;
            }
            else
            {
                emission = ButtonRed; strength = ButtonHovered ? 0.95f : 0.30f;
            }
            if (buttonMat.HasProperty("_EmissionColor")) buttonMat.SetColor("_EmissionColor", emission * strength);
            if (buttonMat.HasProperty("_Color"))
                buttonMat.SetColor("_Color", ButtonHovered && !RequestPending && !PedestrianServed ? Color.Lerp(buttonBaseColor, Color.white, 0.18f) : buttonBaseColor);
        }

        if (ledMat != null)
        {
            Color c; bool on;
            if (Phase == TrafficPhase.PedestrianWalk) { c = GreenOn; on = true; }
            else if (Phase == TrafficPhase.PedestrianFlash) { c = GreenOn; on = Mathf.FloorToInt(PhaseTimer * walkFlashRate * 2f) % 2 == 0; }
            else if (RequestPending) { c = YellowOn; on = Mathf.FloorToInt(Time.time * 2.5f) % 2 == 0; }
            else if (PedestrianServed) { c = GreenOn; on = true; }
            else { c = new Color(0.35f, 0.55f, 0.95f); on = false; }
            SetLamp(ledMat, c, on);
        }
    }
}
