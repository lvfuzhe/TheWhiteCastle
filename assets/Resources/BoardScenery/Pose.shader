Shader "WhiteCastle/Painted Board Figures"
{
    Properties
    {
        [PerRendererData] _MainTex ("Paint atlas", 2D) = "white" {}
        [HideInInspector] _PoseTime ("Animation time", Float) = 0
        [HideInInspector] _ArtRight ("Board pixel right", Vector) = (1,0,0,0)
        [HideInInspector] _ArtDown ("Board pixel down", Vector) = (0,-1,0,0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off ZWrite Off ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"

            struct Input
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
                float4 rig : TEXCOORD1;
                float4 offsets : TEXCOORD2;
                float4 timing : TEXCOORD3;
            };
            struct Varying { float4 position : SV_POSITION; float2 uv : TEXCOORD0; half4 tint : COLOR; };
            sampler2D _MainTex;
            float _PoseTime;
            float4 _ArtRight, _ArtDown, _MainTex_TexelSize;

            Varying Vert(Input i)
            {
                Varying o;
                o.position = UnityObjectToClipPos(i.position);
                o.uv = i.uv;
                o.tint = 1;
                int code = (int)floor(i.rig.x * .5);
                if (code == 0) return o;

                bool shadow = code > 4;
                int kind = shadow ? code - 4 : code;
                float u = i.rig.x - 2 * code, v = i.rig.y;
                float w = i.rig.z, h = i.rig.w;
                float2 origin = i.uv - float2(u*w, -v*h) * abs(_MainTex_TexelSize.xy);
                float seed = dot(origin, float2(17.3, 5.7));
                float time = _PoseTime * (1 + .1 * sin(seed)) + seed;
                float2 d = 0;
                float z = 0, light = 1;

                if (kind == 1)
                {
                    float phase = frac(time * (.31 + .04*sin(seed*9)));
                    float windup = smoothstep(.01,.20,phase)*(1-smoothstep(.22,.48,phase));
                    float accent = smoothstep(.18,.51,phase)*(1-smoothstep(.63,.94,phase));
                    if (i.timing.x > 1.5)
                        accent = smoothstep(.30,.39,phase)*(1-smoothstep(.43,.75,phase));
                    else if (i.timing.x > .5)
                    {
                        accent = .5-.5*cos(phase*6.283185);
                        windup = 1-accent;
                    }
                    d = i.offsets.xy * accent + i.offsets.zw * windup;
                }
                else if (kind == 2)
                {
                    float gait = time * 3.3;
                    float leg = smoothstep(.52,.90,v);
                    float nod = (1-smoothstep(.12,.55,u)) * (1-leg);
                    d.x = w*(.08*leg*sin(gait + u*6) + .025*nod*cos(gait));
                    d.y = h*(.035*cos(2*gait)*(1-leg) - .065*leg*max(0,sin(gait+u*6)) + .055*nod*sin(gait));
                    z = w*(.12 + .06*cos(gait))*(1-leg);
                    light += .035*(1-leg)*cos(gait);
                }
                else
                {
                    // Each silhouette supplies its own wing span; the neck, beak
                    // and torso stay on the printed outline throughout the beat.
                    float reach = i.offsets.x;
                    float flap = .58 + .50 * sin(time*2.7);
                    d.y = reach*(cos(flap)-1);
                    z = abs(reach)*sin(flap);
                    d.x = .16*z;
                    light += .13*abs(reach)/h*cos(flap*2);
                }
                // Project the relief and its shadow onto the board's inclined viewing plane.
                d += z * (shadow ? float2(.22,.20) : float2(-.06,-.09));
                if (shadow) d += float2(.018,.023) * h;
                float3 worldOffset = d.x*_ArtRight.xyz + d.y*_ArtDown.xyz;
                o.position += mul(UNITY_MATRIX_VP, float4(worldOffset,0));
                o.tint = shadow ? half4(.09,.11,.12,.22) : half4(light,light,light,1);
                return o;
            }

            half4 Frag(Varying i) : SV_Target { return tex2D(_MainTex,i.uv) * i.tint; }
            ENDCG
        }
    }
}
