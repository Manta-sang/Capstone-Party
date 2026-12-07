using UnityEngine;
using UnityEngine.SceneManagement;

// Resolve actual world-space floor bounds, then place the collider's feet on it.
public static class PartyCornerSpawn
{
    public static Bounds VisibleFloor(Bounds floor,Camera camera)
    {
        if(camera==null)return floor;
        var plane=new Plane(Vector3.up,new Vector3(0,floor.max.y,0));
        Vector3[] p=new Vector3[4];
        for(int i=0;i<4;i++){
            var ray=camera.ViewportPointToRay(new Vector3((i&1)==0?.08f:.92f,(i&2)==0?.08f:.92f,0));
            if(!plane.Raycast(ray,out float distance))return floor;
            p[i]=ray.GetPoint(distance);
        }
        Vector3 min=floor.min,max=floor.max;
        min.x=Mathf.Max(min.x,Mathf.Max(p[0].x,p[2].x));max.x=Mathf.Min(max.x,Mathf.Min(p[1].x,p[3].x));
        min.z=Mathf.Max(min.z,Mathf.Max(p[0].z,p[1].z));max.z=Mathf.Min(max.z,Mathf.Min(p[2].z,p[3].z));
        floor.SetMinMax(min,max);return floor;
    }
    public static Bounds FloorBounds(Scene scene, string floorName)
    {
        foreach(var root in scene.GetRootGameObjects())
            foreach(var c in root.GetComponentsInChildren<Collider>(true))
                if(c.name==floorName && c.enabled && !c.isTrigger)return c.bounds;
        throw new System.InvalidOperationException("Spawn floor missing: "+floorName);
    }
    public static Vector3 Corner(Bounds floor,int slot,float inset)
    {
        float x=Mathf.Max(0,floor.extents.x-inset),z=Mathf.Max(0,floor.extents.z-inset);
        return new Vector3(floor.center.x+((slot&1)==0?-x:x),floor.max.y,floor.center.z+((slot&2)==0?-z:z));
    }
    public static void Place(GameObject player,Vector3 surface,Vector3 lookAt)
    {
        player.transform.position=surface;
        Vector3 direction=lookAt-surface;direction.y=0;
        if(direction.sqrMagnitude>.001f)player.transform.rotation=Quaternion.LookRotation(direction);
        Physics.SyncTransforms();
        float bottom=float.PositiveInfinity;
        foreach(var c in player.GetComponentsInChildren<Collider>())if(!c.isTrigger)bottom=Mathf.Min(bottom,c.bounds.min.y);
        if(!float.IsInfinity(bottom))player.transform.position+=Vector3.up*(surface.y-bottom+.04f);
        var body=player.GetComponent<Rigidbody>();if(body!=null)body.position=player.transform.position;
        Physics.SyncTransforms();
        Debug.Log("[Corner spawn] "+player.name+" feet="+surface+" root="+player.transform.position);
    }
}
