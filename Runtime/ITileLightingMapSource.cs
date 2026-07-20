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
        /// 取得某格的光學屬性。albedo 為 linear RGB；
        /// 空格慣例：透光率 1、albedo 黑（光可通過但不反彈）。
        /// </summary>
        void GetCellOptics(Vector3Int cell, out float transmittance, out Vector3 albedoLinear);

        /// <summary>
        /// 取得某格「天花板層」的光學屬性，回傳該格是否有天花板。
        /// 天花板在 3D 中是高度 1 的牆頂，斜投影下繪製位置比實體方塊北移一格，
        /// 系統據此把遮光位置下移一格、並把天花板顯示的光照北移一格（見 LightPropagator）。
        /// 沒有天花板概念的來源不必實作，預設回傳 false（行為與未支援前相同）。
        /// </summary>
        bool TryGetCeilingOptics(Vector3Int cell, out float transmittance, out Vector3 albedoLinear)
        {
            transmittance = 1f;
            albedoLinear = Vector3.zero;
            return false;
        }

        /// <summary>
        /// 取得某格「天花板層以外」的光學屬性（Tilemap 來源 = Wall > Ground），
        /// 供地面光照平面在天花板與地板重疊的格子讀到地板屬性。預設同 GetCellOptics。
        /// </summary>
        void GetCellOpticsWithoutCeiling(
            Vector3Int cell,
            out float transmittance,
            out Vector3 albedoLinear
        )
        {
            GetCellOptics(cell, out transmittance, out albedoLinear);
        }

        /// <summary>
        /// 地圖內容變更時觸發，訂閱者（系統）據此重建光學屬性快取並重算光照。
        /// </summary>
        event Action MapChanged;
    }
}
