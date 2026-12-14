Shader "WhiteCastle/Board Surface"
{
    Properties
    {
        [PerRendererData] _MainTex ("Artwork", 2D) = "white" {}
        _StrokeColor ("Stroke Color", Color) = (0,0,0,0)
        _StrokeWidth ("Stroke Width", Float) = 0
        _GlowStrength ("Glow Strength", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "IgnoreProjector"="True" "RenderType"="Transparent" "CanUseSpriteAtlas"="False" }
        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.0
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            struct Input
            {
                float4 vertex : POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 shape : TEXCOORD1;
            };

            struct Varyings
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float4 shape : TEXCOORD1;
                float2 canvasPosition : TEXCOORD2;
            };

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            half4 _StrokeColor;
            float _StrokeWidth, _GlowStrength;
            float4 _ClipRect;

            Varyings Vert(Input v)
            {
                Varyings o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.color = v.color;
                o.uv = v.uv;
                o.shape = v.shape;
                o.canvasPosition = v.vertex.xy;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                // The arched outline supplies its edge distance through the mesh.
                float distance = i.shape.x;
                if (i.shape.w >= 0.0)
                {
                    float2 halfSize = i.shape.xy;
                    float radius = i.shape.z;
                    float2 edge = abs((2.0 * i.uv - 1.0) * halfSize) - halfSize + radius;
                    distance = length(max(edge, 0.0)) + min(max(edge.x, edge.y), 0.0) - radius;
                }
                // Cover the pixel footprint in screen space, regardless of board scale or angle.
                float pixel = max(fwidth(distance), 0.0001);
                half fillCoverage = saturate(0.5 - distance / pixel);
                if (i.shape.w > 0.0)
                    fillCoverage -= saturate(0.5 - (distance + i.shape.w) / pixel);
                half outerCoverage = saturate(0.5 + (_StrokeWidth - distance) / pixel);
                float2 halfTexel = abs(_MainTex_TexelSize.xy) * 0.5;
                half4 fill = tex2D(_MainTex, clamp(i.uv, halfTexel, 1.0 - halfTexel)) * i.color;
                fill.a *= fillCoverage;
                half strokeAlpha = _StrokeColor.a * (outerCoverage - fillCoverage);
                half4 result = half4(fill.rgb * fill.a + _StrokeColor.rgb * strokeAlpha, fill.a + strokeAlpha);
                if (_GlowStrength > 0)
                {
                    half glow = saturate(1.0 - max(0.0, distance - 5.0) / lerp(30.0, 50.0, _GlowStrength));
                    half glowAlpha = glow * glow * 0.85 * lerp(0.20, 1.0, _GlowStrength) * (1.0 - result.a);
                    result += half4(half3(1.0, 0.70, 0.05) * glowAlpha, glowAlpha);
                }
                #ifdef UNITY_UI_CLIP_RECT
                result *= UnityGet2DClipping(i.canvasPosition, _ClipRect);
                #endif
                return result;
            }
            ENDCG
        }
    }
}
