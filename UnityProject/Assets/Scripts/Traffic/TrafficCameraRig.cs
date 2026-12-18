using UnityEngine;

// 主摄像机多档机位：4 个过街路口近景（0=南口，1=东口，2=北口，3=西口）+ 街区全景（overviewIndex），
// 数字键 1-4 直接切换，C/Tab 轮换，切换时平滑过渡。
public class TrafficCameraRig : MonoBehaviour
{
    public Camera cam;

    [Header("机位（与信号灯顺序一致，最后一个为全景）")]
    public Vector3[] viewPositions = new Vector3[0];
    public Vector3[] viewEulers = new Vector3[0];
    public float[] viewFovs = new float[0];
    public int overviewIndex = 4;
    public int currentView = 0;

    public int CurrentView { get { return currentView; } }
    public bool IsOverview { get { return currentView == overviewIndex; } }
    public bool IsBlending { get { return blend < 1f; } }

    private int fromView = 0;
    private float blend = 1f;

    private void Start()
    {
        if (cam == null) cam = Camera.main;
        fromView = currentView;
        blend = 1f;
        Apply();
    }

    public void SetView(int index, bool instant)
    {
        if (viewPositions == null || index < 0 || index >= viewPositions.Length) return;
        if (cam == null) cam = Camera.main;
        if (instant)
        {
            currentView = index;
            fromView = index;
            blend = 1f;
            Apply();
            return;
        }
        if (index == currentView) return;
        fromView = currentView;
        currentView = index;
        blend = 0f;
    }

    public void Cycle()
    {
        if (viewPositions == null || viewPositions.Length == 0) return;
        SetView((currentView + 1) % viewPositions.Length, false);
    }

    private void Update()
    {
        if (cam == null) cam = Camera.main;
        if (cam == null) return;
        if (blend < 1f)
        {
            blend = Mathf.Min(1f, blend + Time.unscaledDeltaTime / 0.6f);
            Apply();
        }
    }

    private void Apply()
    {
        if (cam == null || viewPositions == null || viewPositions.Length == 0) return;
        int a = Mathf.Clamp(fromView, 0, viewPositions.Length - 1);
        int b = Mathf.Clamp(currentView, 0, viewPositions.Length - 1);
        float k = Mathf.SmoothStep(0f, 1f, blend);
        Vector3 pos = Vector3.Lerp(viewPositions[a], viewPositions[b], k);
        Quaternion rot = Quaternion.Slerp(Quaternion.Euler(viewEulers[a]), Quaternion.Euler(viewEulers[b]), k);
        cam.transform.SetPositionAndRotation(pos, rot);
        cam.fieldOfView = Mathf.Lerp(viewFovs[a], viewFovs[b], k);
    }
}
