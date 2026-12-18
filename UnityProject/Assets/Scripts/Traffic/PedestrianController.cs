using UnityEngine;

// 行人控制器：等待 -> 过街 -> 到达对面。动画由 Animator 的 Bool 参数 "Walking" 驱动。
public class PedestrianController : MonoBehaviour
{
    public enum PedestrianState { Waiting, Crossing, Arrived }

    [Header("路径（世界坐标，y 会被忽略）")]
    public Vector3 waitPosition;
    public Vector3[] waypoints;

    [Header("运动")]
    public float walkSpeed = 1.3f;

    [Header("动画")]
    public Animator animator;
    public string walkingParameter = "Walking";

    public PedestrianState State { get; private set; }
    public bool IsWaiting { get { return State == PedestrianState.Waiting; } }
    public bool HasArrived { get { return State == PedestrianState.Arrived; } }

    /// <summary>过街总路程（米），用于计算行人绿灯时长。</summary>
    public float CrossingDistance
    {
        get
        {
            if (waypoints == null || waypoints.Length == 0) return 0f;
            float total = 0f;
            Vector3 prev = waitPosition;
            for (int i = 0; i < waypoints.Length; i++)
            {
                total += Horizontal(waypoints[i], prev);
                prev = waypoints[i];
            }
            return total;
        }
    }

    public float WalkSpeed { get { return walkSpeed; } }

    private int waypointIndex;
    private Vector3 standingYawForward = Vector3.forward;
    private int walkingParamHash;

    private void Awake()
    {
        walkingParamHash = Animator.StringToHash(walkingParameter);
        if (animator == null) animator = GetComponentInChildren<Animator>();
    }

    private void Start()
    {
        if (waypoints != null && waypoints.Length > 0)
            standingYawForward = HorizontalDir(waitPosition, waypoints[0]); // face the first step: toward the button / crosswalk
        ResetToStart();
    }

    public void ResetToStart()
    {
        State = PedestrianState.Waiting;
        waypointIndex = 0;
        transform.position = new Vector3(waitPosition.x, transform.position.y, waitPosition.z);
        if (standingYawForward.sqrMagnitude > 0.001f)
            transform.rotation = Quaternion.LookRotation(standingYawForward, Vector3.up);
        if (animator != null)
        {
            animator.SetBool(walkingParamHash, false);
            animator.Play("Idle", 0, 0f);
        }
    }

    public void StartCrossing()
    {
        if (State != PedestrianState.Waiting) return;
        if (waypoints == null || waypoints.Length == 0)
        {
            State = PedestrianState.Arrived;
            return;
        }
        State = PedestrianState.Crossing;
        waypointIndex = 0;
        if (animator != null) animator.SetBool(walkingParamHash, true);
    }

    private void Update()
    {
        if (State != PedestrianState.Crossing) return;

        float step = walkSpeed * Time.deltaTime;
        Vector3 pos = transform.position;

        while (step > 0f && waypointIndex < waypoints.Length)
        {
            Vector3 target = waypoints[waypointIndex];
            target.y = pos.y;
            Vector3 delta = target - pos;
            delta.y = 0f;
            float dist = delta.magnitude;
            if (dist <= 0.0001f)
            {
                waypointIndex++;
                continue;
            }

            Vector3 dir = delta / dist;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(dir, Vector3.up), 360f * Time.deltaTime);

            if (dist <= step)
            {
                pos = target;
                step -= dist;
                waypointIndex++;
            }
            else
            {
                pos += dir * step;
                step = 0f;
            }
        }

        transform.position = pos;

        if (waypointIndex >= waypoints.Length)
        {
            State = PedestrianState.Arrived;
            if (animator != null) animator.SetBool(walkingParamHash, false);
        }
    }

    private static float Horizontal(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x, dz = a.z - b.z;
        return Mathf.Sqrt(dx * dx + dz * dz);
    }

    private static Vector3 HorizontalDir(Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        d.y = 0f;
        return d.sqrMagnitude > 0.0001f ? d.normalized : Vector3.forward;
    }
}
