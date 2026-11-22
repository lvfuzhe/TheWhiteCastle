Shader "WhiteCastle/Board Surface"
{
    Properties
    {
        [PerRendererData] _MainTex ("Artwork", 2D) = "white" {}
        _StrokeColor ("Stroke Color", Color) = (0,0,0,0)
        _StrokeWidth ("Stroke Width", Float) = 0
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
            #include "UnityCG.cginc"

            struct Input
            {
                float4 vertex : POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float3 shape : TEXCOORD1;
            };

            struct Varyings
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                float3 shape : TEXCOORD1;
            };

            sampler2D _MainTex;
            half4 _StrokeColor;
            float _StrokeWidth;

            Varyings Vert(Input v)
            {
                Varyings o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.color = v.color;
                o.uv = v.uv;
                o.shape = v.shape;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 halfSize = i.shape.xy;
                float radius = i.shape.z;
                float2 edge = abs((2.0 * i.uv - 1.0) * halfSize) - halfSize + radius;
                float distance = length(max(edge, 0.0)) + min(max(edge.x, edge.y), 0.0) - radius;
                // Cover the pixel footprint in screen space, regardless of board scale or angle.
                float pixel = max(fwidth(distance), 0.0001);
                half fillCoverage = saturate(0.5 - distance / pixel);
                half outerCoverage = saturate(0.5 + (_StrokeWidth - distance) / pixel);
                half4 fill = tex2D(_MainTex, i.uv) * i.color;
                fill.a *= fillCoverage;
                half strokeAlpha = _StrokeColor.a * (outerCoverage - fillCoverage);
                return half4(fill.rgb * fill.a + _StrokeColor.rgb * strokeAlpha, fill.a + strokeAlpha);
            }
            ENDCG
        }
    }
}
