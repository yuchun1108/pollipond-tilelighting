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
                + "設 1 為降級模式：天花板完全不受光、也不做天花板的 3D 位移"
        )]
        [Range(1, 4)]
        public int TextureSubdivisions = 2;

        [Header("牆面光照")]
        [Tooltip(
            "牆面被光「直接照射」時的加亮倍率，模擬 3D 中垂直牆面正對光源的受光角度；"
                + "繞牆或反彈照到的牆維持原亮度。0 = 關閉"
        )]
        [Range(0f, 2f)]
        public float WallDirectBoost = 0.8f;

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
