using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace Module.TileLighting
{
    /// <summary>
    /// 以 Tilemap 為資料來源的地圖光學屬性供應者：
    /// 由 Ground/Wall/Ceiling 三層 Tilemap 查本元件的 tile 光學屬性表
    /// （優先序 Ceiling > Wall > Ground），tile 變更時自動通知系統重建。
    /// 本檔是整個 package 唯一依賴 UnityEngine.Tilemaps 的執行期程式。
    /// </summary>
    public class TilemapLightingMapSource : TileLightingMapSource
    {
        /// <summary>
        /// 單一 tile 的光學屬性。
        /// </summary>
        [Serializable]
        public class TileOpticsEntry
        {
            [Tooltip("對應的 tile 資產")]
            public TileBase Tile;

            [Tooltip("透光率：1 = 全透（地板）、0 = 不透光（牆）、中間值 = 半透光（如玻璃）")]
            [Range(0f, 1f)]
            public float Transmittance = 1f;

            [Tooltip("表面顏色，反彈光會被染成這個顏色再擴散出去")]
            public Color Albedo = Color.gray;
        }

        [SerializeField]
        [Tooltip("地板層 Tilemap，其 layoutGrid 也作為座標轉換依據")]
        private Tilemap _groundTilemap;

        [SerializeField]
        [Tooltip("牆壁層 Tilemap（面朝南的牆正面），查光學屬性時優先於地板層，可留空")]
        private Tilemap _wallTilemap;

        [SerializeField]
        [Tooltip("天花板層 Tilemap（黑色不透光的牆頂），查光學屬性時優先序最高，可留空")]
        private Tilemap _ceilingTilemap;

        [SerializeField]
        [Tooltip("tile 光學屬性表；沒列在表裡的 tile 視為全透光地板（albedo 灰）")]
        private List<TileOpticsEntry> _tileEntries = new();

        private Dictionary<TileBase, TileOpticsEntry> _lookup;
        private Vector3 _defaultAlbedo;

        /// <inheritdoc/>
        public override Vector2 CellSize => _groundTilemap.layoutGrid.cellSize;

        /// <inheritdoc/>
        public override Vector3Int WorldToCell(Vector3 worldPosition)
        {
            return _groundTilemap.layoutGrid.WorldToCell(worldPosition);
        }

        /// <inheritdoc/>
        // 不支援 cell gap
        public override Vector2 WorldToCellContinuous(Vector3 worldPosition)
        {
            Grid grid = _groundTilemap.layoutGrid;
            Vector3 local = grid.WorldToLocal(worldPosition);
            Vector3 cellSize = grid.cellSize;
            return new Vector2(local.x / cellSize.x, local.y / cellSize.y);
        }

        /// <inheritdoc/>
        public override Vector3 CellToWorld(Vector3Int cell)
        {
            return _groundTilemap.layoutGrid.CellToWorld(cell);
        }

        /// <inheritdoc/>
        public override void GetCellOptics(
            Vector3Int cell,
            out float transmittance,
            out Vector3 albedoLinear
        )
        {
            if (TryGetCeilingOptics(cell, out transmittance, out albedoLinear))
            {
                return;
            }
            GetCellOpticsWithoutCeiling(cell, out transmittance, out albedoLinear);
        }

        /// <inheritdoc/>
        public override bool TryGetCeilingOptics(
            Vector3Int cell,
            out float transmittance,
            out Vector3 albedoLinear
        )
        {
            TileBase tile = _ceilingTilemap != null ? _ceilingTilemap.GetTile(cell) : null;
            if (tile == null)
            {
                transmittance = 1f;
                albedoLinear = Vector3.zero;
                return false;
            }
            LookupOptics(tile, out transmittance, out albedoLinear);
            return true;
        }

        /// <inheritdoc/>
        public override void GetCellOpticsWithoutCeiling(
            Vector3Int cell,
            out float transmittance,
            out Vector3 albedoLinear
        )
        {
            TileBase tile = _wallTilemap != null ? _wallTilemap.GetTile(cell) : null;
            if (tile == null && _groundTilemap != null)
            {
                tile = _groundTilemap.GetTile(cell);
            }

            if (tile == null)
            {
                // 空格：光照常穿過，但沒有表面可反彈
                transmittance = 1f;
                albedoLinear = Vector3.zero;
                return;
            }
            LookupOptics(tile, out transmittance, out albedoLinear);
        }

        /// <summary>
        /// 查 tile 光學屬性表；沒登記的 tile 視為全透光地板（albedo 灰）。
        /// </summary>
        private void LookupOptics(TileBase tile, out float transmittance, out Vector3 albedoLinear)
        {
            if (_lookup == null)
            {
                RebuildLookup();
            }

            if (_lookup.TryGetValue(tile, out TileOpticsEntry entry))
            {
                transmittance = entry.Transmittance;
                Color albedo = entry.Albedo.linear;
                albedoLinear = new Vector3(albedo.r, albedo.g, albedo.b);
            }
            else
            {
                transmittance = 1f;
                albedoLinear = _defaultAlbedo;
            }
        }

        private void OnEnable()
        {
            Tilemap.tilemapTileChanged += OnTilemapTileChanged;
        }

        private void OnDisable()
        {
            Tilemap.tilemapTileChanged -= OnTilemapTileChanged;
        }

        private void OnValidate()
        {
            // Inspector 改屬性表時重建 lookup 並重算（僅 Play 中有訂閱者）
            _lookup = null;
            NotifyMapChanged();
        }

        private void RebuildLookup()
        {
            _lookup = new Dictionary<TileBase, TileOpticsEntry>();
            foreach (TileOpticsEntry entry in _tileEntries)
            {
                if (entry.Tile != null)
                {
                    _lookup[entry.Tile] = entry;
                }
            }
            Color gray = Color.gray.linear;
            _defaultAlbedo = new Vector3(gray.r, gray.g, gray.b);
        }

        private void OnTilemapTileChanged(Tilemap tilemap, Tilemap.SyncTile[] tiles)
        {
            if (tilemap == _groundTilemap || tilemap == _wallTilemap || tilemap == _ceilingTilemap)
            {
                NotifyMapChanged();
            }
        }
    }
}
