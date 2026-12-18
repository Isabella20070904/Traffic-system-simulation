using UnityEngine;

// ---------------------------------------------------------------------------
// Compatibility stubs for classes that the original repository referenced but
// never published (they lived in external Asset Store packages / scene-only
// scripts). They keep the original core scripts compiling and running in the
// minimal demonstration scene.
// ---------------------------------------------------------------------------

public class PopulationSystemManager : MonoBehaviour
{
    public GameObject pointPrefab;
}

public static class CommonUtils
{
    public static int[] GetRandomPrefabIndexes(int count, ref GameObject[] prefabs)
    {
        int total = prefabs != null ? prefabs.Length : 0;
        int[] indexes = new int[Mathf.Max(0, count)];
        for (int i = 0; i < indexes.Length; i++)
        {
            indexes[i] = total > 0 ? Random.Range(0, total) : 0;
        }
        return indexes;
    }
}

public class SemaphorePeople : MonoBehaviour
{
    public bool CAR_CAN = true;
    public bool FLICKER = false;
    public int HOW_MANY = 0;
}

public class SemaphoreSimulator : MonoBehaviour
{
}

public class AddTrailer : MonoBehaviour
{
    public void Init()
    {
    }
}

public class ParentOfTrailer : MonoBehaviour
{
    public GameObject PAR;
}

public class BcycleGyroController : MonoBehaviour
{
    public bool tempStop;
}

public static class CarWheelsRotation
{
    public static float AngleSigned(Vector3 forward, Vector3 targetDirection, Vector3 up)
    {
        return Vector3.SignedAngle(forward, targetDirection, up);
    }
}
