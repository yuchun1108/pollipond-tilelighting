using System.Collections.Generic;
using UnityEngine;

namespace Module.TileLighting
{
    /// <summary>
    /// 純程式資料來源：不依賴 Tilemap，由外部程式用 SetCell 寫入每格的透光率與 albedo，
    /// 適合自製地圖資料結構的專案。沒設定過的格子視為空格（全透光、不反彈）。
    /// 座標系為軸對齊的均勻網格：cell (0, 0) 的左下角在 Origin，每格尺寸 CellSize。
    /// </summary>
    public class ScriptedLightingMapSource : TileLightingMapSource
    {
        [SerializeField]
        [Tooltip("cell (0, 0) 左下角的世界座標")]
        private Vector2 _origin = Vector2.zero;

        [SerializeField]
        [Tooltip("每格的世界尺寸")]
        private Vector2 _cellSize = Vector2.one;

        private struct CellOptics
        {
            public float Transmittance;
            public Vector3 AlbedoLinear;
        }

        private readonly Dictionary<Vector2Int, CellOptics> _cells = new();

        /// <inheritdoc/>
        public override Vector2 CellSize => _cellSize;

        /// <summary>
        /// 寫入一格的光學屬性（albedo 給 sRGB 顏色，內部轉 linear），會自動觸發重建。
        /// 牆給 transmittance 0、地板給 1、半透光材質給中間值。
        /// </summary>
        public void SetCell(Vector2Int cell, float transmittance, Color albedo)
        {
            Color linear = albedo.linear;
            _cells[cell] = new CellOptics
            {
                Transmittance = Mathf.Clamp01(transmittance),
                AlbedoLinear = new Vector3(linear.r, linear.g, linear.b),
            };
            NotifyMapChanged();
        }

        /// <summary>
        /// 清除一格（回到空格：全透光、不反彈）。
        /// </summary>
        public void ClearCell(Vector2Int cell)
        {
            if (_cells.Remove(cell))
            {
                NotifyMapChanged();
            }
        }

        /// <summary>
        /// 清空全部格子。
        /// </summary>
        public void ClearAll()
        {
            if (_cells.Count > 0)
            {
                _cells.Clear();
                NotifyMapChanged();
            }
        }

        /// <inheritdoc/>
        public override Vector3Int WorldToCell(Vector3 worldPosition)
        {
            Vector2 continuous = WorldToCellContinuous(worldPosition);
            return new Vector3Int(
                Mathf.FloorToInt(continuous.x),
                Mathf.FloorToInt(continuous.y),
                0
            );
        }

        /// <inheritdoc/>
        public override Vector2 WorldToCellContinuous(Vector3 worldPosition)
        {
            return new Vector2(
                (worldPosition.x - _origin.x) / _cellSize.x,
                (worldPosition.y - _origin.y) / _cellSize.y
            );
        }

        /// <inheritdoc/>
        public override Vector3 CellToWorld(Vector3Int cell)
        {
            return new Vector3(
                _origin.x + cell.x * _cellSize.x,
                _origin.y + cell.y * _cellSize.y,
                0f
            );
        }

        /// <inheritdoc/>
        public override void GetCellOptics(
            Vector3Int cell,
            out float transmittance,
            out Vector3 albedoLinear
        )
        {
            if (_cells.TryGetValue(new Vector2Int(cell.x, cell.y), out CellOptics optics))
            {
                transmittance = optics.Transmittance;
                albedoLinear = optics.AlbedoLinear;
            }
            else
            {
                transmittance = 1f;
                albedoLinear = Vector3.zero;
            }
        }

        private void OnValidate()
        {
            _cellSize.x = Mathf.Max(0.01f, _cellSize.x);
            _cellSize.y = Mathf.Max(0.01f, _cellSize.y);
        }
    }
}
