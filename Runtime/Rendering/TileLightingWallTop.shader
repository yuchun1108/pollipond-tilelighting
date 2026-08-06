// 牆頂專用的 sprite shader（給 WallTop Tilemap 的 TilemapRenderer 用）。
// 以「2D/Sprite-Unlit-Default」為底，把上色用的光照換成牆頂專用光照貼圖——
// 該貼圖由 WallTopLightBuilder 以相鄰地板的平均算出，解析度與漸層都與地板獨立。
// 取樣前先減掉 Wall Top Height 把畫面位置對回牆頂實際站的那一格。
// 作法是先除掉稍後全螢幕壓暗會乘上的 factor，再乘上 footprint 的 factor。
Shader "TileLighting/WallTop"
{
    Properties
    {
        _MainTex ("Sprite Texture", 2D) = "white" {}
        [MaterialToggle] _ZWrite("ZWrite", Float) = 0

        // Legacy properties. They're here so that materials using this shader can gracefully fallback to the legacy sprite shader.
        [HideInInspector] _Color ("Tint", Color) = (1,1,1,1)
        [HideInInspector] PixelSnap ("Pixel snap", Float) = 0
        [HideInInspector] _RendererColor ("RendererColor", Color) = (1,1,1,1)
        [HideInInspector] _AlphaTex ("External Alpha", 2D) = "white" {}
        [HideInInspector] _EnableExternalAlpha ("Enable External Alpha", Float) = 0
    }

    SubShader
    {
        Tags {"Queue" = "Transparent" "RenderType" = "Transparent" "RenderPipeline" = "UniversalPipeline" }

        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
        Cull Off
        ZWrite [_ZWrite]

        Pass
        {
            HLSLPROGRAM
            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/Core2D.hlsl"
            #include "TileLightingCommon.hlsl"

            #pragma vertex UnlitVertex
            #pragma fragment UnlitFragment

            struct Attributes
            {
                COMMON_2D_INPUTS
                half4 color : COLOR;
                UNITY_SKINNED_VERTEX_INPUTS
            };

            struct Varyings
            {
                COMMON_2D_OUTPUTS
                half4 color : COLOR;
            };

            #include "Packages/com.unity.render-pipelines.universal/Shaders/2D/Include/2DCommon.hlsl"

            // GPU Instancing
            #pragma multi_compile_instancing
            #pragma multi_compile _ DEBUG_DISPLAY SKINNED_SPRITE

            // NOTE: Do not ifdef the properties here as SRP batcher can not handle different layouts.
            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
            CBUFFER_END

            Varyings UnlitVertex(Attributes input)
            {
                UNITY_SKINNED_VERTEX_COMPUTE(input);
                SetUpSpriteInstanceProperties();
                input.positionOS = UnityFlipSprite(input.positionOS, unity_SpriteProps.xy);

                Varyings o = CommonUnlitVertex(input);
                o.color = input.color *_Color * unity_SpriteColor;
                return o;
            }

            half4 UnlitFragment(Varyings input) : SV_Target
            {
                half4 color = CommonUnlitFragment(input, input.color);

                // 世界座標必須與 composite 用同一套推導（由 positionCS 反推），不能用頂點內插值：
                // 兩者數學上同一點但浮點結果差最後幾個 bit，取樣點落在 texel 邊界時會各自
                // 取到不同子格，預除補償抵銷不掉，畫面上留下 1px 亮線（相機移動時忽隱忽現）
                float2 screenUV = input.positionCS.xy / _ScaledScreenParams.xy;
                float2 worldPosXY = ComputeWorldSpacePosition(
                    screenUV,
                    UNITY_NEAR_CLIP_VALUE,
                    UNITY_MATRIX_I_VP
                ).xy;

                // 除掉全螢幕壓暗、換成牆頂該吃的光；系統沒運作時完全不動
                half3 screenFactor = SampleTileLightFactor(worldPosXY);
                half3 topFactor = SampleTileLightWallTopFactor(worldPosXY);
                color.rgb *= lerp(half3(1.0, 1.0, 1.0), topFactor / screenFactor, _TileLightActive);
                return color;
            }
            ENDHLSL
        }
    }
}
