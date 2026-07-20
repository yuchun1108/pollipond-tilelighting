// Tile 光照全螢幕壓暗 shader：
// 用硬體乘法混合（Blend DstColor Zero）把畫面乘上「ambient + 該位置的 tile 光照」，
// 光照貼圖 1 tile = 1 pixel，取樣時做 UV smoothstep 重整（Hermite 內插）讓漸層平滑無菱形稜線。
Shader "Hidden/TileLighting/Composite"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "TileLightingComposite"

            ZWrite Off
            ZTest Always
            Cull Off
            Blend DstColor Zero

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "TileLightingCommon.hlsl"

            struct Attributes
            {
                uint vertexID : SV_VertexID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                // 螢幕 pixel -> 世界座標（ComputeWorldSpacePosition 內部處理各平台 Y 翻轉）
                float2 screenUV = input.positionCS.xy / _ScaledScreenParams.xy;
                float3 worldPos = ComputeWorldSpacePosition(
                    screenUV,
                    UNITY_NEAR_CLIP_VALUE,
                    UNITY_MATRIX_I_VP
                );

                half3 factor = SampleTileLightFactor(worldPos.xy);
                return half4(factor, 1.0);
            }
            ENDHLSL
        }
    }
}
