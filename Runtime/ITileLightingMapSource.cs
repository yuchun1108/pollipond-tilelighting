using System;
using UnityEngine;

namespace Module.TileLighting
{
    /// <summary>
    /// 光照系統的地圖資料來源抽象：提供世界↔cell 座標轉換與每格光學屬性，
    /// 讓核心演算法與 Tilemap 徹底解耦。場景元件型來源繼承 TileLightingMapSource；
    /// 純 C# 資料層（不依賴 MonoBehaviour）可直接實作本 interface，
    /// 以 TileLightingSystem.SetMapSource 注入。
    /// </summary>
    public interface ITileLightingMapSource
    {
        /// <summary>
        /// 每格的世界尺寸。
        /// </summary>
        Vector2 CellSize { get; }

        /// <summary>
        /// 世界座標轉 cell 座標。
        /// </summary>
        Vector3Int WorldToCell(Vector3 worldPosition);

        /// <summary>
        /// 世界座標轉 cell 座標空間的連續座標（cell (i, j) 的中心是 (i + 0.5, j + 0.5)），
        /// 供光源的次格（sub-cell）位置使用。
        /// </summary>
        Vector2 WorldToCellContinuous(Vector3 worldPosition);

        /// <summary>
        /// cell 座標轉該格左下角的世界座標。
        /// </summary>
        Vector3 CellToWorld(Vector3Int cell);

        /// <summary>
        /// 實心區的圖面在畫面上相對格線的位移（cell 單位）。
        /// 牆頂 sprite 通常靠 tileAnchor 往上偏移，光照的明暗邊界要跟著偏才會對齊圖面。
        /// 沒有位移的來源回傳零。
        /// </summary>
        Vector2 SolidDisplayOffset => Vector2.zero;

        /// <summary>
        /// 該格是否為實心區（完全不透光、不反彈）；非實心區必定透光。
        /// </summary>
        bool IsSolid(Vector3Int cell);

        /// <summary>
        /// 該格地板的表面顏色（linear RGB），黑 = 不反彈。實心區不會被查詢。
        /// </summary>
        Vector3 GetAlbedo(Vector3Int cell);

        /// <summary>
        /// 地圖內容變更時觸發，訂閱者（系統）據此重建光學屬性快取並重算光照。
        /// </summary>
        event Action MapChanged;
    }
}
