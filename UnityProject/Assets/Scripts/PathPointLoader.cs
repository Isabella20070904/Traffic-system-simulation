using System.Collections.Generic;
using UnityEngine;

// The original project filled WalkPath.pathPoint / pathPointTransform with an editor tool from the
// missing "Population System" package. This loader does the same at runtime from a child object
// named "points" (one empty per waypoint, in driving order).
[DefaultExecutionOrder(-100)]
[RequireComponent(typeof(CarWalkPath))]
public class PathPointLoader : MonoBehaviour
{
    [Tooltip("Child object containing one empty transform per waypoint, in driving order.")]
    public Transform pointsRoot;

    private void Awake()
    {
        CarWalkPath path = GetComponent<CarWalkPath>();
        if (path == null) return;

        if (pointsRoot == null)
        {
            pointsRoot = transform.Find("points");
        }
        if (pointsRoot == null) return;

        List<Vector3> points = new List<Vector3>();
        List<GameObject> pointObjects = new List<GameObject>();
        foreach (Transform child in pointsRoot)
        {
            pointObjects.Add(child.gameObject);
            points.Add(child.position);
        }

        path.pathPoint = points;
        path.pathPointTransform = pointObjects;
    }
}
