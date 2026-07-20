using System;
using UnityEngine;

namespace Module.TileLighting
{
    /// <summary>
    /// 光照計算範圍內每個「子格」光學屬性（透光率、albedo）的攤平快取，
    /// 由 ITileLightingMapSource 重建、供 LightPropagator 讀取。index = y * Width + x。
    /// 每 tile 細分成 Subdivisions × Subdivisions 個子格，提高光場解析度、
    /// 並讓牆面亮光止於牆的表面子格（不暈染到另一側）。
    /// </summary>
    public class LightingGrid
    {
        /// <summary>
        /// 每 tile 的細分數。
        /// </summary>
        public int Subdivisions { get; private set; } = 1;

        /// <summary>
        /// 範圍寬度（子格）。
        /// </summary>
        public int Width { get; private set; }

        /// <summary>
        /// 範圍高度（子格）。
        /// </summary>
        public int Height { get; private set; }

        /// <summary>
        /// 範圍左下角的 cell 座標。
        /// </summary>
        public Vector3Int OriginCell { get; private set; }

        /// <summary>
        /// 範圍寬度（tile）。
        /// </summary>
        public int TileWidth { get; private set; }

        /// <summary>
        /// 範圍高度（tile）。
        /// </summary>
        public int TileHeight { get; private set; }

        /// <summary>
        /// 每 tile 是否為天花板（螢幕位置，index = tileY * TileWidth + tileX），
        /// 供 LightPropagator 做天花板顯示位移。
        /// </summary>
        public bool[] TileCeiling { get; private set; } = Array.Empty<bool>();

        /// <summary>
        /// 範圍內是否有任何天花板格，沒有時顯示位移整段跳過。
        /// </summary>
        public bool HasCeiling { get; private set; }

        /// <summary>
        /// 每子格透光率。
        /// </summary>
        public float[] Transmittance { get; private set; } = Array.Empty<float>();

        /// <summary>
        /// 每子格表面顏色（linear RGB），空格為黑（不反彈）。
        /// </summary>
        public Vector3[] Albedo { get; private set; } = Array.Empty<Vector3>();

        /// <summary>
        /// 牆子格的表面法線（指向相鄰透光格的平均方向，單位化），
        /// 供牆面直射加亮判斷朝向；非牆或牆內部為零向量。
        /// </summary>
        public Vector2[] Normal { get; private set; } = Array.Empty<Vector2>();

        /// <summary>
        /// 範圍內總子格數。
        /// </summary>
        public int CellCount => Width * Height;

        /// <summary>
        /// 由地圖資料來源重建快取，每 tile 展開成 subdivisions × subdivisions 個子格。
        /// 光學屬性的解讀（tile 查表、空格慣例）由 MapSource 決定。
        /// </summary>
        public void Rebuild(ITileLightingMapSource source, BoundsInt bounds, int subdivisions)
        {
            Subdivisions = Mathf.Max(1, subdivisions);
            TileWidth = bounds.size.x;
            TileHeight = bounds.size.y;
            Width = TileWidth * Subdivisions;
            Height = TileHeight * Subdivisions;
            OriginCell = new Vector3Int(bounds.xMin, bounds.yMin, 0);

            int count = CellCount;
            if (Transmittance.Length < count)
            {
                Transmittance = new float[count];
                Albedo = new Vector3[count];
                Normal = new Vector2[count];
            }
            int tileCount = TileWidth * TileHeight;
            if (TileCeiling.Length < tileCount)
            {
                TileCeiling = new bool[tileCount];
            }
            HasCeiling = false;

            // 細分 ≥2 時考慮 3D：天花板是高度 1 的牆頂，斜投影下繪製位置比實體方塊北移一格，
            // 遮光要放在「北鄰有天花板」的格子（方塊 footprint）；天花板自身那格改讀
            // 天花板層以外的屬性，讓最北天花板與北側地板重疊的格子在地面光照平面是
            // 可通行地板（光源可存在）。細分 1 無法呈現格內漸層，維持螢幕空間遮光、
            // 由 LightPropagator 在顯示端把天花板歸零。
            bool shiftCeiling = Subdivisions >= 2;

            for (int tileY = 0; tileY < bounds.size.y; tileY++)
            {
                for (int tileX = 0; tileX < bounds.size.x; tileX++)
                {
                    var cell = new Vector3Int(OriginCell.x + tileX, OriginCell.y + tileY, 0);
                    bool ceilingHere = source.TryGetCeilingOptics(
                        cell,
                        out float ceilingTransmittance,
                        out Vector3 ceilingAlbedo
                    );
                    TileCeiling[tileY * TileWidth + tileX] = ceilingHere;
                    HasCeiling |= ceilingHere;

                    float transmittance;
                    Vector3 albedo;
                    if (shiftCeiling)
                    {
                        if (
                            source.TryGetCeilingOptics(
                                cell + Vector3Int.up,
                                out float northTransmittance,
                                out Vector3 northAlbedo
                            )
                        )
                        {
                            transmittance = northTransmittance;
                            albedo = northAlbedo;
                        }
                        else
                        {
                            source.GetCellOpticsWithoutCeiling(cell, out transmittance, out albedo);
                        }
                    }
                    else if (ceilingHere)
                    {
                        transmittance = ceilingTransmittance;
                        albedo = ceilingAlbedo;
                    }
                    else
                    {
                        source.GetCellOpticsWithoutCeiling(cell, out transmittance, out albedo);
                    }

                    for (int subY = 0; subY < Subdivisions; subY++)
                    {
                        int rowStart = (tileY * Subdivisions + subY) * Width + tileX * Subdivisions;
                        for (int subX = 0; subX < Subdivisions; subX++)
                        {
                            Transmittance[rowStart + subX] = transmittance;
                            Albedo[rowStart + subX] = albedo;
                        }
                    }
                }
            }

            RebuildNormals();
        }

        /// <summary>
        /// 替每個牆子格算表面法線：指向 4 個相鄰透光格的平均方向（單位化），
        /// 牆內部（沒有透光鄰格）為零向量。
        /// </summary>
        private void RebuildNormals()
        {
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int index = y * Width + x;
                    if (LightPropagator.IsFloor(Transmittance[index]))
                    {
                        Normal[index] = Vector2.zero;
                        continue;
                    }

                    float nx = 0f;
                    float ny = 0f;
                    if (x + 1 < Width && LightPropagator.IsFloor(Transmittance[index + 1]))
                    {
                        nx += 1f;
                    }
                    if (x - 1 >= 0 && LightPropagator.IsFloor(Transmittance[index - 1]))
                    {
                        nx -= 1f;
                    }
                    if (y + 1 < Height && LightPropagator.IsFloor(Transmittance[index + Width]))
                    {
                        ny += 1f;
                    }
                    if (y - 1 >= 0 && LightPropagator.IsFloor(Transmittance[index - Width]))
                    {
                        ny -= 1f;
                    }

                    var normal = new Vector2(nx, ny);
                    Normal[index] = normal == Vector2.zero ? Vector2.zero : normal.normalized;
                }
            }
        }
    }
}
