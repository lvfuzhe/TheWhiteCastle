using UnityEngine;
using UnityEngine.UI;

// Bright workstation markers and aqua auxiliary hints leave the real artwork still.
public sealed class TabletopTokenPulse : MonoBehaviour
{
    private Graphic glow;
    private Graphic fill;
    private bool workstation, selected, scaleGlow;
    private float openedAt;
    public bool IsAvailable { get; private set; }

    public void Configure(Graphic halo,Graphic surface=null,bool boardTarget=false,bool isSelected=false,bool expand=true)
    {
        glow = halo;fill=surface;workstation=boardTarget;selected=isSelected;scaleGlow=expand;
        SetAvailable(false);
    }

    public void SetAvailable(bool available)
    {
        if (IsAvailable == available && glow.enabled == available) return;
        IsAvailable = available;
        enabled = available;
        glow.enabled = available;
        if(fill!=null) fill.enabled=available;
        if (available)
        {
            openedAt = Time.unscaledTime;
            RenderPulse(0f);
        }
    }

    private void Update() { RenderPulse(Time.unscaledTime - openedAt); }

    private void RenderPulse(float elapsed)
    {
        // Board targets pulse once a second; auxiliary hints retain their slower pulse.
        var brightness = 0.5f + 0.5f * Mathf.Cos(elapsed * (workstation?2f:1f) * Mathf.PI);
        if(workstation)
        {
            var color=selected?new Color(.25f,1f,1f):Color.Lerp(new Color(1f,.67f,.10f),new Color(1f,.98f,.65f),brightness);
            color.a=Mathf.Lerp(selected?.65f:.30f,1f,brightness);glow.color=color;
            if(fill!=null) fill.color=new Color(color.r,color.g,color.b,Mathf.Lerp(selected?.10f:.03f,selected?.27f:.19f,brightness));
            if (scaleGlow) glow.rectTransform.localScale=Vector3.one*Mathf.Lerp(1f,1.035f,brightness);
        }
        else
        {
            glow.color = new Color(0.05f, 0.94f, 1f, Mathf.Lerp(0.25f, 0.95f, brightness));
            glow.rectTransform.localScale = Vector3.one * Mathf.Lerp(1.04f, 1.13f, brightness);
        }
    }

    private void OnDisable() { if (glow != null) glow.enabled = false;if(fill!=null)fill.enabled=false; }
}
