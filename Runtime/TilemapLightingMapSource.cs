using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Tilemaps;

namespace Module.TileLighting
{
    /// <summary>
    /// 以 Tilemap 為資料來源的地圖光學屬性供應者：
    /// WallTop 層有 tile 的格子就是實心區（不透光、不反彈），其餘格子必定透光，
    /// 表面顏色由 Ground 層的 tile 查本元件的 albedo 表決定；tile 變更時自動通知系統重建。
    /// 本檔是整個 package 唯一依賴 UnityEngine.Tilemaps 的執行期程式。
    /// </summary>
    public class TilemapLightingMapSource : TileLightingMapSource
    {
        /// <summary>
        /// 單一 tile 的表面顏色設定。
        /// </summary>
        [Serializable]
        public class TileAlbedoEntry
        {
            [Tooltip("對應的 tile 資產")]
            public TileBase Tile;

            [Tooltip("表面顏色，反彈光會被染成這個顏色再擴散出去")]
            public Color Albedo = Color.white;
        }

        [SerializeField]
        [Tooltip("地板層 Tilemap，其 layoutGrid 也作為座標轉換依據")]
        private Tilemap _groundTilemap;

        [SerializeField]
        [Tooltip("牆頂層 Tilemap，有 tile 的格子即為實心區（完全不透光）")]
        private Tilemap _wallTopTilemap;

        [SerializeField]
        [Tooltip("地板 tile 的表面顏色表；沒列在表裡的 tile 一律視為白色")]
        private List<TileAlbedoEntry> _tileEntries = new();

        private Dictionary<TileBase, TileAlbedoEntry> _lookup;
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
        // 牆頂 sprite 靠 tileAnchor 往上偏移繪製，相對預設置中（0.5）的差就是圖面位移
        public override Vector2 SolidDisplayOffset =>
            _wallTopTilemap == null
                ? Vector2.zero
                : new Vector2(
                    _wallTopTilemap.tileAnchor.x - 0.5f,
                    _wallTopTilemap.tileAnchor.y - 0.5f
                );

        /// <inheritdoc/>
        public override bool IsSolid(Vector3Int cell)
        {
            return _wallTopTilemap != null && _wallTopTilemap.GetTile(cell) != null;
        }

        /// <inheritdoc/>
        public override Vector3 GetAlbedo(Vector3Int cell)
        {
            return LookupAlbedo(_groundTilemap != null ? _groundTilemap.GetTile(cell) : null);
        }

        /// <summary>
        /// 查 tile 的表面顏色表；沒鋪 tile 的空格不反彈（黑），沒登記的 tile 視為白色。
        /// </summary>
        private Vector3 LookupAlbedo(TileBase tile)
        {
            if (tile == null)
            {
                return Vector3.zero;
            }

            if (_lookup == null)
            {
                RebuildLookup();
            }

            if (_lookup.TryGetValue(tile, out TileAlbedoEntry entry))
            {
                Color albedo = entry.Albedo.linear;
                return new Vector3(albedo.r, albedo.g, albedo.b);
            }
            return _defaultAlbedo;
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
            // Inspector 改顏色表時重建 lookup 並重算（僅 Play 中有訂閱者）
            _lookup = null;
            NotifyMapChanged();
        }

        private void RebuildLookup()
        {
            _lookup = new Dictionary<TileBase, TileAlbedoEntry>();
            foreach (TileAlbedoEntry entry in _tileEntries)
            {
                if (entry.Tile != null)
                {
                    _lookup[entry.Tile] = entry;
                }
            }
            Color white = Color.white.linear;
            _defaultAlbedo = new Vector3(white.r, white.g, white.b);
        }

        private void OnTilemapTileChanged(Tilemap tilemap, Tilemap.SyncTile[] tiles)
        {
            if (tilemap == _groundTilemap || tilemap == _wallTopTilemap)
            {
                NotifyMapChanged();
            }
        }
    }
}
