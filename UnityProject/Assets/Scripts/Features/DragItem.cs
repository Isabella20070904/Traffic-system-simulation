using UnityEngine;

// Minimal rebuild of the original Features/DragItem.cs (the original depends on UnityEngine.UI.Text,
// which is not included in this project). Behaviour for world objects is unchanged; UI dragging is omitted.
public class DragItem : MonoBehaviour
{
    private static bool editable = false;
    private Vector3 mOffset;
    private float mZCoord;
    private GameObject parentGameObject;

    public void EnableEdit()
    {
        editable = !editable;
        Debug.Log("Drag Something! " + editable);
    }

    public void OnMouseDown()
    {
        mZCoord = Camera.main.WorldToScreenPoint(transform.position).z;
        if (transform.parent != null && transform.parent.tag == "Piece")
        {
            parentGameObject = transform.parent.gameObject;
            mOffset = parentGameObject.transform.position - GetMouseAsWorldPoint();
        }
        else
        {
            mOffset = transform.position - GetMouseAsWorldPoint();
        }
    }

    private Vector3 GetMouseAsWorldPoint()
    {
        Vector3 mousePoint = Input.mousePosition;
        mousePoint.z = mZCoord;
        return Camera.main.ScreenToWorldPoint(mousePoint);
    }

    public void OnMouseDrag()
    {
        if (!editable) return;
        if (parentGameObject != null)
            parentGameObject.transform.position = GetMouseAsWorldPoint() + mOffset;
        else
            transform.position = GetMouseAsWorldPoint() + mOffset;
    }

    private void Start()
    {
        parentGameObject = null;
    }
}
