using UnityEngine;

// 屏幕左上角状态面板 + 3D 按钮上方的“点击按钮”提示 + 键盘快捷键分发。
// 纯 IMGUI，不依赖 Canvas / EventSystem。
public class TrafficDemoHud : MonoBehaviour
{
    public TrafficSignalController[] signals = new TrafficSignalController[0];
    public TrafficCameraRig cameraRig;
    public bool visible = true;

    private GUIStyle panelStyle, titleStyle, lineStyle, rowStyle, hintBoxStyle, hintTextStyle, tipStyle;
    private Texture2D panelTex, hintTex;
    private Font uiFont;
    private bool ready;

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.H) || Input.GetKeyDown(KeyCode.F1)) visible = !visible;
        if (cameraRig == null) return;

        for (int i = 0; i < 4; i++)
        {
            if (Input.GetKeyDown(KeyCode.Alpha1 + i)) cameraRig.SetView(i, false);
        }
        if (Input.GetKeyDown(KeyCode.C) || Input.GetKeyDown(KeyCode.Tab)) cameraRig.Cycle();

        if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.E) || Input.GetKeyDown(KeyCode.Return))
        {
            TrafficSignalController focused = FocusedSignal();
            if (focused != null && !cameraRig.IsOverview) focused.RequestCrossing();
        }
        if (Input.GetKeyDown(KeyCode.R))
        {
            if (cameraRig.IsOverview) TrafficSignalController.ResetAll();
            else
            {
                TrafficSignalController focused = FocusedSignal();
                if (focused != null) focused.ResetDemo();
            }
        }
    }

    private TrafficSignalController FocusedSignal()
    {
        if (signals == null || signals.Length == 0) return null;
        int v = cameraRig != null ? cameraRig.CurrentView : 0;
        if (v >= 0 && v < signals.Length) return signals[v];
        return signals[0];
    }

    private string ViewName()
    {
        int v = cameraRig != null ? cameraRig.CurrentView : 0;
        if (v >= 0 && signals != null && v < signals.Length && signals[v] != null) return signals[v].displayName;
        return "全景";
    }

    private void Init()
    {
        if (ready) return;
        ready = true;
        try
        {
            uiFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "Microsoft YaHei UI", "SimHei", "PingFang SC", "Arial" }, 18);
        }
        catch { uiFont = null; }

        panelTex = MakeTex(new Color(0.04f, 0.06f, 0.09f, 0.80f));
        hintTex = MakeTex(new Color(0.04f, 0.06f, 0.09f, 0.86f));

        panelStyle = new GUIStyle { normal = { background = panelTex }, border = new RectOffset(0, 0, 0, 0), padding = new RectOffset(0, 0, 0, 0) };
        titleStyle = new GUIStyle { font = uiFont, fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.UpperLeft, wordWrap = false };
        titleStyle.normal.textColor = new Color(1f, 1f, 1f, 0.96f);
        lineStyle = new GUIStyle { font = uiFont, fontSize = 17, alignment = TextAnchor.UpperLeft, wordWrap = false };
        lineStyle.normal.textColor = new Color(0.88f, 0.92f, 0.97f, 0.96f);
        rowStyle = new GUIStyle { font = uiFont, fontSize = 16, alignment = TextAnchor.UpperLeft, wordWrap = false };
        rowStyle.normal.textColor = new Color(0.80f, 0.85f, 0.92f, 0.96f);
        tipStyle = new GUIStyle { font = uiFont, fontSize = 14, alignment = TextAnchor.UpperLeft, wordWrap = false };
        tipStyle.normal.textColor = new Color(0.68f, 0.74f, 0.82f, 0.95f);
        hintBoxStyle = new GUIStyle { normal = { background = hintTex }, border = new RectOffset(0, 0, 0, 0) };
        hintTextStyle = new GUIStyle { font = uiFont, fontSize = 17, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = false };
        hintTextStyle.normal.textColor = new Color(1f, 0.86f, 0.22f, 1f);
    }

    private static Texture2D MakeTex(Color c)
    {
        Texture2D t = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        t.SetPixel(0, 0, c);
        t.Apply();
        t.hideFlags = HideFlags.HideAndDontSave;
        return t;
    }

    private static Color PhaseColor(TrafficSignalController sig)
    {
        switch (sig.Phase)
        {
            case TrafficPhase.VehicleGreen: return new Color(0.40f, 1f, 0.52f, 1f);
            case TrafficPhase.VehicleYellow: return new Color(1f, 0.82f, 0.25f, 1f);
            case TrafficPhase.PedestrianWalk: return new Color(0.35f, 0.95f, 1f, 1f);
            case TrafficPhase.PedestrianFlash: return new Color(1f, 0.85f, 0.30f, 1f);
            default: return new Color(1f, 0.45f, 0.35f, 1f);
        }
    }

    private void OnGUI()
    {
        if (!visible || signals == null || signals.Length == 0) return;
        Init();

        float s = Mathf.Clamp(Screen.height / 1080f, 0.72f, 1.6f);
        TrafficSignalController focused = FocusedSignal();
        if (focused == null) return;

        // ------------------------------------------------------------ panel
        int signalCount = signals.Length;
        float panelW = 640f * s;
        float panelH = (318f + signalCount * 23f) * s;
        Rect panel = new Rect(20f * s, 20f * s, panelW, panelH);
        GUI.Box(panel, GUIContent.none, panelStyle);

        float x = panel.x + 20f * s;
        float y = panel.y + 12f * s;
        titleStyle.fontSize = Mathf.RoundToInt(22f * s);
        GUI.Label(new Rect(x, y, panelW - 40f * s, 30f * s), "行人过街信号 · 交互演示    视角：" + ViewName(), titleStyle);
        y += 36f * s;

        Color green = new Color(0.40f, 1f, 0.52f, 1f);
        Color yellow = new Color(1f, 0.82f, 0.25f, 1f);
        Color red = new Color(1f, 0.42f, 0.35f, 1f);
        Color dim = new Color(0.88f, 0.92f, 0.97f, 0.96f);

        lineStyle.fontSize = Mathf.RoundToInt(17f * s);

        // vehicle lamp line
        string vText; Color vCol;
        if (focused.Phase == TrafficPhase.VehicleGreen) { vText = "● 绿灯：车辆正常通行"; vCol = green; }
        else if (focused.Phase == TrafficPhase.VehicleYellow) { vText = "● 黄灯：车辆减速，能停则停"; vCol = yellow; }
        else { vText = "● 红灯：车辆在停止线前停车"; vCol = red; }
        lineStyle.normal.textColor = vCol;
        GUI.Label(new Rect(x, y, panelW - 40f * s, 26f * s), "车行信号   " + vText, lineStyle);
        y += 26f * s;

        // pedestrian lamp line
        string pText; Color pCol;
        if (focused.Phase == TrafficPhase.PedestrianWalk) { pText = "● 绿灯：可以通行"; pCol = green; }
        else if (focused.Phase == TrafficPhase.PedestrianFlash) { pText = "● 绿闪：请尽快通过"; pCol = yellow; }
        else { pText = "● 红灯：请在人行道等待"; pCol = red; }
        lineStyle.normal.textColor = pCol;
        GUI.Label(new Rect(x, y, panelW - 40f * s, 26f * s), "行人信号   " + pText, lineStyle);
        y += 28f * s;

        // status line
        lineStyle.normal.textColor = dim;
        GUI.Label(new Rect(x, y, panelW - 40f * s, 26f * s), "当前状态   " + StatusText(focused), lineStyle);
        y += 25f * s;

        lineStyle.normal.textColor = new Color(0.72f, 0.80f, 0.90f, 0.96f);
        GUI.Label(new Rect(x, y, panelW - 40f * s, 26f * s), SecondaryText(focused), lineStyle);
        y += 30f * s;

        // all crossings list
        rowStyle.fontSize = Mathf.RoundToInt(16f * s);
        int currentView = cameraRig != null ? cameraRig.CurrentView : 0;
        GUI.Label(new Rect(x, y, panelW - 40f * s, 22f * s), "各路口状态（数字键 1-4 切换视角，C 轮换/全景）：", tipStyle);
        y += 21f * s;
        for (int i = 0; i < signals.Length; i++)
        {
            TrafficSignalController sig = signals[i];
            if (sig == null) continue;
            bool isFocus = (i == currentView);
            rowStyle.normal.textColor = PhaseColor(sig);
            string row = (isFocus ? "▶ " : "   ") + (i + 1) + ". " + sig.displayName + "    " + sig.ShortState;
            if (sig.RequestPending) row += "（已按按钮，等待停车）";
            GUI.Label(new Rect(x + 8f * s, y, panelW - 48f * s, 22f * s), row, rowStyle);
            y += 23f * s;
        }
        y += 6f * s;

        // instructions
        lineStyle.fontSize = Mathf.RoundToInt(15f * s);
        lineStyle.normal.textColor = new Color(0.90f, 0.92f, 0.95f, 0.95f);
        GUI.Label(new Rect(x, y, panelW - 40f * s, 22f * s), "操作：鼠标左键点击信号灯杆上的红色按钮，或按 空格 / E 按下当前路口按钮", lineStyle);
        y += 22f * s;
        tipStyle.fontSize = Mathf.RoundToInt(14f * s);
        GUI.Label(new Rect(x, y, panelW - 40f * s, 22f * s), "R 重置当前路口（全景时为全部重置）  ·  C 切换下一个机位  ·  H 隐藏/显示面板", tipStyle);

        // ------------------------------------------------------------ world button hint (focused crossing view only)
        if (cameraRig != null && !cameraRig.IsOverview && !cameraRig.IsBlending) DrawButtonHint(focused, s);
    }

    private string StatusText(TrafficSignalController sig)
    {
        switch (sig.Phase)
        {
            case TrafficPhase.VehicleGreen:
                if (sig.RequestPending) return "已按下按钮 — 等待绿灯结束，车辆将停车让行";
                if (sig.PedestrianServed) return "行人已通过，车辆恢复正常通行（按 R 重置本路口）";
                return "行人正在路边等待，车辆正常通行";
            case TrafficPhase.VehicleYellow: return "黄灯 — 车辆减速，能安全停车则停";
            case TrafficPhase.AllRedBeforeWalk:
                return sig.CrosswalkOccupied ? "全红清空 — 等待斑马线上的车辆驶离冲突区" : "全红清空路口 — 即将放行行人";
            case TrafficPhase.PedestrianWalk: return "行人绿灯 — 车辆停车让行，行人正在过街";
            case TrafficPhase.PedestrianFlash: return "行人绿灯闪烁 — 行人请尽快通过";
            case TrafficPhase.AllRedBeforeVehicle: return "全红 — 即将恢复车行绿灯";
        }
        return "";
    }

    private string SecondaryText(TrafficSignalController sig)
    {
        float left = sig.TimeLeftInPhase;
        switch (sig.Phase)
        {
            case TrafficPhase.VehicleGreen:
                if (sig.RequestPending) return string.Format("车行绿灯保持中：{0:F1} s 后转黄灯", left);
                if (sig.PedestrianServed) return "本次过街已完成，可按 R 重置回初始状态";
                return "按一下按钮，模拟行人发出过街请求（该路口两个方向的车都会停车让行）";
            case TrafficPhase.VehicleYellow: return string.Format("黄灯剩余 {0:F1} s", left);
            case TrafficPhase.AllRedBeforeWalk:
                return sig.CrosswalkOccupied ? "车辆检测：斑马线仍有车辆，行人不放行" : string.Format("全红剩余 {0:F1} s", left);
            case TrafficPhase.PedestrianWalk: return string.Format("行人绿灯剩余 {0:F1} s（按过街距离与步速计算）", left);
            case TrafficPhase.PedestrianFlash: return string.Format("绿闪剩余 {0:F1} s", left);
            case TrafficPhase.AllRedBeforeVehicle: return string.Format("全红剩余 {0:F1} s", left);
        }
        return "";
    }

    private void DrawButtonHint(TrafficSignalController sig, float s)
    {
        Camera cam = Camera.main;
        if (cam == null || sig.buttonAnchor == null) return;
        if (sig.Phase != TrafficPhase.VehicleGreen || sig.RequestPending || sig.PedestrianServed) return;

        Vector3 sp = cam.WorldToScreenPoint(sig.buttonAnchor.position + Vector3.up * 0.28f);
        if (sp.z <= 0.1f) return;

        float w = (sig.ButtonHovered ? 104f : 128f) * s;
        float h = 32f * s;
        Rect box = new Rect(sp.x - w * 0.5f, Screen.height - sp.y - h - 8f * s, w, h);
        GUI.Box(box, GUIContent.none, hintBoxStyle);
        hintTextStyle.fontSize = Mathf.RoundToInt(16f * s);
        hintTextStyle.normal.textColor = sig.ButtonHovered ? new Color(1f, 1f, 0.6f, 1f) : new Color(1f, 0.86f, 0.22f, 1f);
        GUI.Label(box, sig.ButtonHovered ? "点击！" : "点击按钮", hintTextStyle);
    }
}
