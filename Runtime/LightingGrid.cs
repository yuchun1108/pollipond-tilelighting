using System;
using UnityEngine;

namespace Module.TileLighting
{
    /// <summary>
    /// 光照計算範圍內每個「子格」光學屬性（是否實心、albedo）的攤平快取，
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
        /// 每子格是否為實心區（完全不透光、不反彈）。
        /// </summary>
        public bool[] Solid { get; private set; } = Array.Empty<bool>();

        /// <summary>
        /// 每子格表面顏色（linear RGB），空格與實心區為黑（不反彈）。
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
        /// 光照平面就是地板平面，實心區貼齊格線；牆頂 sprite 的抬高位移由
        /// TileLighting/WallTop shader 在取樣時處理，不烘進這裡。
        /// 光學屬性的解讀（實心區判斷、空格慣例）由 MapSource 決定。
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
            if (Solid.Length < count)
            {
                Solid = new bool[count];
                Albedo = new Vector3[count];
                Normal = new Vector2[count];
            }

            for (int tileY = 0; tileY < TileHeight; tileY++)
            {
                for (int tileX = 0; tileX < TileWidth; tileX++)
                {
                    var cell = new Vector3Int(OriginCell.x + tileX, OriginCell.y + tileY, 0);
                    bool solid = source.IsSolid(cell);
                    // 實心區不反彈
                    Vector3 albedo = solid ? Vector3.zero : source.GetAlbedo(cell);

                    for (int subY = 0; subY < Subdivisions; subY++)
                    {
                        int rowStart = (tileY * Subdivisions + subY) * Width + tileX * Subdivisions;
                        for (int subX = 0; subX < Subdivisions; subX++)
                        {
                            Solid[rowStart + subX] = solid;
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
                    if (!Solid[index])
                    {
                        Normal[index] = Vector2.zero;
                        continue;
                    }

                    float nx = 0f;
                    float ny = 0f;
                    if (x + 1 < Width && !Solid[index + 1])
                    {
                        nx += 1f;
                    }
                    if (x - 1 >= 0 && !Solid[index - 1])
                    {
                        nx -= 1f;
                    }
                    if (y + 1 < Height && !Solid[index + Width])
                    {
                        ny += 1f;
                    }
                    if (y - 1 >= 0 && !Solid[index - Width])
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
