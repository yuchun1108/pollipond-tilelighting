using System;
using UnityEngine;

namespace Module.TileLighting
{
    /// <summary>
    /// 地圖資料來源的 MonoBehaviour 基底：實作 ITileLightingMapSource，
    /// 供場景元件型的資料來源繼承（Tilemap 用 TilemapLightingMapSource，
    /// 自製資料用 ScriptedLightingMapSource）。
    /// 非 MonoBehaviour 的純 C# 資料層直接實作 ITileLightingMapSource 即可，不需經過本類別。
    /// </summary>
    public abstract class TileLightingMapSource : MonoBehaviour, ITileLightingMapSource
    {
        /// <inheritdoc/>
        public event Action MapChanged;

        /// <inheritdoc/>
        // 元件本身被銷毀就不能再查詢；子類若還依賴其他物件，要覆寫並一併檢查。
        public virtual bool IsValid => this != null;

        /// <inheritdoc/>
        public abstract Vector2 CellSize { get; }

        /// <inheritdoc/>
        public abstract Vector3Int WorldToCell(Vector3 worldPosition);

        /// <inheritdoc/>
        public abstract Vector2 WorldToCellContinuous(Vector3 worldPosition);

        /// <inheritdoc/>
        public abstract Vector3 CellToWorld(Vector3Int cell);

        /// <inheritdoc/>
        public abstract bool IsSolid(Vector3Int cell);

        /// <inheritdoc/>
        public abstract Vector3 GetAlbedo(Vector3Int cell);

        /// <summary>
        /// 地圖內容變更時由子類呼叫，觸發 MapChanged 通知訂閱者重建快取並重算。
        /// </summary>
        protected void NotifyMapChanged()
        {
            MapChanged?.Invoke();
        }
    }
}
