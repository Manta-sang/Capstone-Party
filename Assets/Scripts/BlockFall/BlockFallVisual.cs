using UnityEngine;
namespace BlockFall {
 public sealed class BlockFallVisual : MonoBehaviour {
  public GameObject warning;
  public GameObject model;
  public GameObject[] variants;
  [Min(1f)] public float spawnHeight = 27f;
  Renderer[] warningRenderers;
  Color[] warningColors;
  MaterialPropertyBlock properties;
  int selected=-1;
  Renderer[][] variantRenderers;
  Bounds damageBounds;
  bool hasBounds;
  int motionSeed;
  bool motionReady;
  bool impactPlayed;
  static AudioClip impactClip;
  AudioSource impactSource;
  float phase, drift, spin, landingYaw, fallExponent, bounceHeight, flutter;
  Vector2 tilt;
  void OnEnable(){hasBounds=false;motionReady=false;impactPlayed=false;}
  public bool TryGetDamageBounds(out Bounds bounds){bounds=damageBounds;return hasBounds && isActiveAndEnabled && model.activeInHierarchy;}
  public void Animate(float remaining,float fallTime,float warningTime,int variantSeed) {
   if(properties==null) {
    properties=new MaterialPropertyBlock(); warningRenderers=warning.GetComponentsInChildren<Renderer>(true);
    warningColors=new Color[warningRenderers.Length];
    for(int i=0;i<warningColors.Length;i++)warningColors[i]=warningRenderers[i].sharedMaterial.color;
    variantRenderers=new Renderer[variants.Length][];
    for(int i=0;i<variants.Length;i++)variantRenderers[i]=variants[i].GetComponentsInChildren<Renderer>(true);
   }
   warning.SetActive(remaining>0); model.SetActive(remaining<=fallTime+.18f);
   if(variants!=null && variants.Length>0) {
    int pick=(variantSeed & int.MaxValue)%variants.Length;
    if(selected!=pick) {for(int i=0;i<variants.Length;i++) variants[i].SetActive(i==pick);selected=pick;}
   }
   if(!motionReady || motionSeed!=variantSeed)ConfigureMotion(variantSeed);
   float fallProgress=1-Mathf.Clamp01(remaining/Mathf.Max(.05f,fallTime));
   float settle=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(.55f,1f,fallProgress));
   float height=Mathf.Lerp(spawnHeight,.8f,Mathf.Pow(fallProgress,fallExponent));
   float sway=Mathf.Sin(fallProgress*Mathf.PI*2+phase)*drift*settle;
   model.transform.localPosition=new Vector3(sway,height/2f,Mathf.Cos(fallProgress*4+phase)*drift*.65f*settle);
   model.transform.localRotation=Quaternion.Euler(
    (tilt.x+Mathf.Sin(fallProgress*flutter+phase)*14)*settle,
    landingYaw+spin*fallProgress*settle,
    (tilt.y+Mathf.Cos(fallProgress*flutter+phase)*12)*settle);
   if(remaining<0){
    if(!impactPlayed){impactPlayed=true;PlayImpact();}
    float age=-remaining;
    float bounce=Mathf.Abs(Mathf.Sin(age*(20+flutter)))*Mathf.Exp(-age*12)*bounceHeight;
    float wobble=Mathf.Sin(age*(32+flutter))*Mathf.Exp(-age*14)*8;
    model.transform.localPosition=new Vector3(0,(.8f+bounce)/2f,0);
    model.transform.localRotation=Quaternion.Euler(wobble,landingYaw,wobble*.65f);
   }
   hasBounds=remaining<=0 && model.activeSelf && selected>=0;
   if(hasBounds){
    var renderers=variantRenderers[selected];
    Bounds current=renderers[0].bounds;
    for(int i=1;i<renderers.Length;i++)current.Encapsulate(renderers[i].bounds);
    // A landing wobble must never make a book dangerous outside its warning cell.
    Vector3 low=current.min,high=current.max;
    low.x=Mathf.Max(low.x,transform.position.x-transform.lossyScale.x*.5f);
    low.z=Mathf.Max(low.z,transform.position.z-transform.lossyScale.z*.5f);
    high.x=Mathf.Min(high.x,transform.position.x+transform.lossyScale.x*.5f);
    high.z=Mathf.Min(high.z,transform.position.z+transform.lossyScale.z*.5f);
    current.SetMinMax(low,high);
    damageBounds=current;
    // Only the landed book is dangerous; never retain the airborne wobble envelope.
   }
   float progress=1-Mathf.Clamp01(remaining/Mathf.Max(.1f,warningTime+fallTime));
   float warningPhase=2*Mathf.PI*(progress+5*progress*progress);
   float pulse=.5f+.5f*Mathf.Sin(warningPhase);
   float alpha=Mathf.Lerp(.12f,1,progress)*Mathf.Lerp(1,.22f+.78f*pulse,Mathf.SmoothStep(.2f,.8f,progress));
   for(int i=0;i<warningRenderers.Length;i++){
    Color c=warningColors[i];c.a=alpha;properties.SetColor("_Color",c);warningRenderers[i].SetPropertyBlock(properties);
   }
  }

  void PlayImpact(){
   if(impactClip==null){
    const int rate=22050;var samples=new float[6615];var random=new System.Random(721);
    for(int i=0;i<samples.Length;i++){float t=i/(float)rate;float noise=(float)random.NextDouble()*2-1;
     samples[i]=.45f*(Mathf.Sin(2*Mathf.PI*(95*t-65*t*t))*Mathf.Exp(-t*23)+noise*Mathf.Exp(-t*48)*.6f);}
    impactClip=AudioClip.Create("Book paper thud",samples.Length,1,rate,false);impactClip.SetData(samples,0);
   }
   if(impactSource==null){impactSource=gameObject.AddComponent<AudioSource>();impactSource.playOnAwake=false;impactSource.spatialBlend=.8f;impactSource.minDistance=5;impactSource.maxDistance=35;impactSource.dopplerLevel=0;}
   impactSource.pitch=.94f+(motionSeed&7)*.017f;impactSource.PlayOneShot(impactClip,.45f);
  }
  void ConfigureMotion(int seed){
   // Every client derives the same motion without changing gameplay's random stream.
   var random=new System.Random(seed);
   motionSeed=seed;motionReady=true;
   phase=(float)random.NextDouble()*Mathf.PI*2;
   int style=random.Next(3);
   drift=Mathf.Lerp(.035f,.12f,(float)random.NextDouble());
   spin=Mathf.Lerp(45,170,(float)random.NextDouble())*(random.Next(2)==0?-1:1);
   landingYaw=random.Next(2)*180f;
   fallExponent=Mathf.Lerp(1.7f,2.3f,(float)random.NextDouble());
   bounceHeight=Mathf.Lerp(.18f,.46f,(float)random.NextDouble());
   flutter=5+style*4;
   tilt=new Vector2(Mathf.Lerp(-32,32,(float)random.NextDouble()),Mathf.Lerp(-26,26,(float)random.NextDouble()));
   if(style==0)spin*=.35f;
   if(style==2)drift*=.5f;
  }
 }
}
