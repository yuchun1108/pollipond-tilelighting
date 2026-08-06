// Tile 光照共用取樣：composite（全螢幕壓暗）與各補償 shader
//（Sprite-Glow 與 TileLighting/ 系列複製版）必須用一模一樣的計算，
// 補償的除法才能與壓暗的乘法精確抵銷。
// 引用前需先 include URP 的 Core.hlsl（TEXTURE2D 等巨集）。
#ifndef TILE_LIGHTING_COMMON_INCLUDED
#define TILE_LIGHTING_COMMON_INCLUDED

// 壓暗乘數的下限：不歸零，讓補償 shader 的預除在全黑處也能精確還原
// （乘 0 任何補償都救不回）。0.001 在畫面上與純黑無法區分（sRGB 約 3/255）。
#define TILE_LIGHT_MIN_FACTOR 0.001

TEXTURE2D(_TileLightTex);
SAMPLER(sampler_TileLightTex);
TEXTURE2D(_TileLightWallTopTex);
SAMPLER(sampler_TileLightWallTopTex);

float4 _TileLightArea;    // xy: 光照範圍左下角世界座標, zw: 1 / 範圍世界尺寸
float4 _TileLightAmbient; // rgb: 環境光下限（linear）
float4 _TileLightTexSize; // xy: 貼圖像素尺寸, zw: 1 / 像素尺寸
float _TileLightActive;   // 1 = 系統運作中（補償 shader 據此決定要不要補償）
float _TileLightSmooth;   // 1 = 平滑漸層, 0 = 每個子格一塊實色
float4 _TileLightWallTop; // x: 牆頂對回 footprint 的世界座標 Y 位移, y: 1 = 牆頂受光, z: 1 = 牆頂平滑漸層
float4 _TileLightWallTopTexSize; // xy: 牆頂貼圖像素尺寸, zw: 1 / 像素尺寸

// 取樣光照貼圖（不含環境光），範圍外為 0。
// 平滑漸層開啟時做 UV smoothstep 重整：單次取樣把 bilinear 升級成 Hermite 內插，
// 漸層平滑無菱形稜線；關閉時直接取樣（貼圖為 Point filter，子格邊界是硬邊）。
half3 SampleTileLightMap(
    TEXTURE2D_PARAM(lightTex, lightSampler),
    float4 texSize,
    float smoothGradient,
    float2 worldPosXY)
{
    float2 lightUV = (worldPosXY - _TileLightArea.xy) * _TileLightArea.zw;
    if (any(lightUV < 0.0) || any(lightUV > 1.0))
    {
        return half3(0.0, 0.0, 0.0);
    }

    float2 sampleUV = lightUV;
    if (smoothGradient > 0.5)
    {
        float2 st = lightUV * texSize.xy - 0.5;
        float2 f = frac(st);
        f = f * f * (3.0 - 2.0 * f);
        sampleUV = (floor(st) + 0.5 + f) * texSize.zw;
    }
    return SAMPLE_TEXTURE2D(lightTex, lightSampler, sampleUV).rgb;
}

// 取樣某世界座標的畫面乘數 saturate(ambient + 光照)。
half3 SampleTileLightFactor(float2 worldPosXY)
{
    half3 light = SampleTileLightMap(
        TEXTURE2D_ARGS(_TileLightTex, sampler_TileLightTex),
        _TileLightTexSize,
        _TileLightSmooth,
        worldPosXY);

    // saturate 保證乘數 <= 1：光只會壓暗、不會過曝提亮；
    // 下限保證乘數 > 0：composite 與補償 shader 用同一下限，除法才能精確抵銷乘法
    return clamp(_TileLightAmbient.rgb + light, TILE_LIGHT_MIN_FACTOR, 1.0);
}

// 牆頂的畫面乘數：牆頂 sprite 畫在抬高的位置，先減掉 _TileLightWallTop.x 對回它實際
// 站的那一格，再讀牆頂專用光照貼圖（CPU 端已用相鄰地板的平均算好，解析度與漸層
// 都與地板獨立，所以兩邊的漸層不會混在一起）。
// 牆頂受光關閉時只剩環境光（光照不到）。
half3 SampleTileLightWallTopFactor(float2 worldPosXY)
{
    if (_TileLightWallTop.y < 0.5)
    {
        return clamp(_TileLightAmbient.rgb, TILE_LIGHT_MIN_FACTOR, 1.0);
    }

    half3 light = SampleTileLightMap(
        TEXTURE2D_ARGS(_TileLightWallTopTex, sampler_TileLightWallTopTex),
        _TileLightWallTopTexSize,
        _TileLightWallTop.z,
        float2(worldPosXY.x, worldPosXY.y - _TileLightWallTop.x));

    return clamp(_TileLightAmbient.rgb + light, TILE_LIGHT_MIN_FACTOR, 1.0);
}

#endif
