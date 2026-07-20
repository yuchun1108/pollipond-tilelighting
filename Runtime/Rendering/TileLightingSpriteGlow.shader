// 發光體 sprite shader（火把、燈、眼睛等）：
// 與 TileLighting/Sprite-Unlit 的差別是多了兩個只有這裡有的功能——
// [HDR] Tint（亮度 > 1 可吃 Bloom）與 Immunity 滑桿（補償強度 0~1 可調，
// 中間值 = 暗處隱約可見）。一般「不被壓暗」的 sprite 用 Sprite-Unlit 即可。
// 原理（預除補償）：全螢幕壓暗是「畫面 × factor」，這裡先把顏色「÷ factor」，
// 稍後被乘回來剛好抵銷；不動渲染順序，物件留在原本的 sorting，會被牆正常遮擋。
// 需要相機開 HDR（預除後顏色 > 1，LDR buffer 會 clamp 導致暗處變暗）。
Shader "TileLighting/Sprite-Glow"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        // HDR：亮度可 > 1，搭配 Bloom 產生光暈（SpriteRenderer.color 是 LDR，HDR 請從這裡給）
        [HDR] _Color ("Tint", Color) = (1, 1, 1, 1)
        // 1 = 完全不受壓暗（自發光）、0 = 正常受光、中間值 = 暗處仍隱約可見
        _Immunity ("Immunity", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Pass
        {
            Name "TileLightingSpriteGlow"

            ZWrite Off
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "TileLightingCommon.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_ST;
            half4 _Color;
            half _Immunity;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float2 worldPosXY : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float3 worldPos = TransformObjectToWorld(input.positionOS);
                output.positionCS = TransformWorldToHClip(worldPos);
                output.worldPosXY = worldPos.xy;
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.color = input.color * _Color;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half4 color = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * input.color;

                // factor 有 TILE_LIGHT_MIN_FACTOR 下限（composite 同一下限），
                // 預除 ÷ factor 與壓暗 × factor 精確抵銷，Ambient 全黑也能還原
                half3 factor = SampleTileLightFactor(input.worldPosXY);
                half3 divisor = lerp(half3(1.0, 1.0, 1.0), factor, _Immunity * _TileLightActive);
                color.rgb /= divisor;
                return color;
            }
            ENDHLSL
        }
    }
}
