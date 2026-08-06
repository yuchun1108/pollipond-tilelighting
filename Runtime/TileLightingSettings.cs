using System;
using UnityEngine;

namespace Module.TileLighting
{
    /// <summary>
    /// Tile 光照系統的全域設定：環境光、反彈、解析度與傳播參數，不含任何 Tilemap 相依。
    /// tile 光學屬性表在 TilemapLightingMapSource 上設定。
    /// 在 Project 視窗 Create > Tile Lighting > Settings 建立。
    /// </summary>
    [CreateAssetMenu(fileName = "TileLightingSettings", menuName = "Tile Lighting/Settings")]
    public class TileLightingSettings : ScriptableObject
    {
        [Header("環境光")]
        [Tooltip("沒有光照時的畫面下限顏色，黑 = 全黑洞穴、深藍 = 夜色")]
        public Color AmbientColor = new(0.03f, 0.03f, 0.05f);

        [Header("反彈光（間接光）")]
        [Tooltip("反彈次數，0 = 只有直接光")]
        [Range(0, 4)]
        public int BounceCount = 1;

        [Tooltip("次級光源強度 = 入射光 × albedo × 此值")]
        [Range(0f, 1f)]
        public float BounceStrength = 0.35f;

        [Tooltip("反彈光每格衰減係數，越小反彈光擴散範圍越短")]
        [Range(0.1f, 0.95f)]
        public float BounceFalloff = 0.6f;

        [Header("解析度")]
        [Tooltip(
            "光照貼圖每 tile 的細分數：越高漸層越細緻、光源移動越平滑，"
                + "且牆面亮光不會暈染到牆的另一側；計算成本約 ×n²。"
                + "設 1 為降級模式：格內沒有子格可表現漸層，牆面立面也不做直向補滿"
        )]
        [Range(1, 4)]
        public int TextureSubdivisions = 2;

        [Tooltip(
            "亮暗之間做平滑漸層。關閉時每個子格是一塊實色（看得到光照網格），"
                + "開啟時貼圖以 Hermite 內插取樣、亮暗平滑過渡"
        )]
        public bool SmoothGradient;

        [Header("光的形狀")]
        [Tooltip(
            "把 8 方向泛洪造成的八角星形補正成正圓。關閉時看得到 8 個軸向偏亮的光芒；"
                + "繞牆繞路多出來的衰減不受影響"
        )]
        public bool CircularFalloff = true;

        [Tooltip(
            "打散光的輪廓，讓光斑看不出特定圖形。數值是光「等效距離」的起伏幅度（格），"
                + "0 = 關閉。噪點錨在世界格線上，光源移動時光斑形狀會跟著地形變化"
        )]
        [Range(0f, 3f)]
        public float LightShapeNoise;

        [Tooltip("噪點的尺度（幾格一個起伏），越小輪廓越碎")]
        [Min(0.1f)]
        public float LightShapeNoiseScale = 4f;

        [Header("牆面光照")]
        [Tooltip(
            "牆面被光「直接照射」時的加亮倍率，模擬 3D 中垂直牆面正對光源的受光角度；"
                + "繞牆或反彈照到的牆維持原亮度。0 = 關閉"
        )]
        [Range(0f, 2f)]
        public float WallDirectBoost = 0.8f;

        [Tooltip("牆頂外側（緊鄰非實心區的那圈）受光。關閉時所有牆頂一律全黑，光照不到")]
        public bool LitWallTop;

        [Tooltip(
            "牆頂 sprite 在畫面上往上偏移的量（格），用來把牆頂對回它實際站的那一格。"
                + "填 WallTop Tilemap 的 Tile Anchor Y 減 0.5；填錯會對到隔壁格，"
                + "但數值本身不影響亮暗"
        )]
        [Range(0f, 2f)]
        public float WallTopHeight = 0.62f;

        [Tooltip("牆頂光照的每 tile 細分數，與地板的 Texture Subdivisions 各自獨立")]
        [Range(1, 4)]
        public int WallTopSubdivisions = 1;

        [Tooltip("牆頂的亮暗平滑漸層，與地板的 Smooth Gradient 各自獨立")]
        public bool WallTopSmoothGradient;

        [Tooltip(
            "牆頂外圈的亮度往牆內流進去的比例，每往內一圈乘一次。"
                + "0 = 只有外圈亮、牆內全黑，1 = 完全流入（內部格 = 周圍已亮格的平均）"
        )]
        [Range(0f, 1f)]
        public float WallTopInwardFlow = 0.5f;

        [Header("傳播")]
        [Tooltip("光強度低於此值就停止傳播")]
        [Min(0.001f)]
        public float CutoffThreshold = 0.01f;

        [Tooltip("防止光穿過兩片斜角相接的牆縫")]
        public bool BlockDiagonalLeak = true;

        /// <summary>
        /// 設定在 Inspector 被修改時觸發，讓系統重建快取並重算。
        /// </summary>
        public event Action Changed;

        private void OnValidate()
        {
            Changed?.Invoke();
        }
    }
}
