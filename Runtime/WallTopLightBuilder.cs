using System;
using System.Collections.Generic;
using UnityEngine;

namespace Module.TileLighting
{
    /// <summary>
    /// 牆頂光照：用牆頂自己的解析度，把相鄰地板的光照平均到牆頂格上，
    /// 再一圈一圈往牆內衰減擴散。純資料運算，不碰場景物件。
    /// </summary>
    public static class WallTopLightBuilder
    {
        // 8 方向鄰居（含對角）：凹角才不會出現突兀的暗塊
        private static readonly int[] s_neighborX = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] s_neighborY = { 0, 0, 1, -1, 1, -1, 1, -1 };

        private static readonly List<int> s_frontier = new();
        private static readonly List<int> s_next = new();

        private static bool[] s_assigned = Array.Empty<bool>();
        private static bool[] s_pending = Array.Empty<bool>();

        /// <summary>
        /// 算出每個牆頂格的光照（linear RGB，不含環境光）寫入 output，
        /// index = y * (grid.TileWidth * wallSubdivisions) + x。
        /// 非實心區的格子不會被畫到牆頂，一律留 0。
        /// </summary>
        /// <param name="grid">地圖光學屬性快取（提供實心區判斷）</param>
        /// <param name="floorLight">地板光照緩衝，解析度為 grid.Subdivisions</param>
        /// <param name="wallSubdivisions">牆頂每 tile 的細分數</param>
        /// <param name="inwardFlow">外圈亮度往牆內流入的比例，每往內一圈乘一次</param>
        /// <param name="cutoff">亮度低於此值就不再往內推，避免掃過整片實心區</param>
        /// <param name="output">輸出緩衝，長度至少為牆頂格總數</param>
        public static void Build(
            LightingGrid grid,
            Vector3[] floorLight,
            int wallSubdivisions,
            float inwardFlow,
            float cutoff,
            Vector3[] output
        )
        {
            int width = grid.TileWidth * wallSubdivisions;
            int height = grid.TileHeight * wallSubdivisions;
            int count = width * height;

            if (s_assigned.Length < count)
            {
                s_assigned = new bool[count];
                s_pending = new bool[count];
            }
            Array.Clear(s_assigned, 0, count);
            Array.Clear(s_pending, 0, count);
            Array.Clear(output, 0, count);
            s_frontier.Clear();

            // 第 0 圈：有相鄰地板的牆頂格 = 那些地板的平均
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if (!IsSolidCell(grid, wallSubdivisions, x, y))
                    {
                        continue;
                    }

                    Vector3 sum = Vector3.zero;
                    int found = 0;
                    for (int d = 0; d < s_neighborX.Length; d++)
                    {
                        int nx = x + s_neighborX[d];
                        int ny = y + s_neighborY[d];
                        if (nx < 0 || ny < 0 || nx >= width || ny >= height)
                        {
                            continue;
                        }
                        if (IsSolidCell(grid, wallSubdivisions, nx, ny))
                        {
                            continue;
                        }
                        sum += AverageFloorLight(grid, floorLight, wallSubdivisions, nx, ny);
                        found++;
                    }

                    if (found == 0)
                    {
                        continue;
                    }
                    int index = y * width + x;
                    Vector3 value = sum / found;
                    output[index] = value;
                    s_assigned[index] = true;
                    // 已經暗到看不見的第 0 圈不當擴散起點：省掉整片實心區的掃描，
                    // 也避免「面向暗房間的那一側」把 0 平均進牆內、讓薄牆比厚岩層更暗
                    if (MaxChannel(value) >= cutoff)
                    {
                        s_frontier.Add(index);
                    }
                }
            }

            if (inwardFlow <= 0f)
            {
                return;
            }

            // 往牆內一圈一圈擴散：每圈取「已指派鄰居」的平均再乘 inwardFlow，逐圈衰減
            while (s_frontier.Count > 0)
            {
                s_next.Clear();
                foreach (int index in s_frontier)
                {
                    int x = index % width;
                    int y = index / width;
                    for (int d = 0; d < s_neighborX.Length; d++)
                    {
                        int nx = x + s_neighborX[d];
                        int ny = y + s_neighborY[d];
                        if (nx < 0 || ny < 0 || nx >= width || ny >= height)
                        {
                            continue;
                        }
                        int nIndex = ny * width + nx;
                        if (s_assigned[nIndex] || s_pending[nIndex])
                        {
                            continue;
                        }
                        if (!IsSolidCell(grid, wallSubdivisions, nx, ny))
                        {
                            continue;
                        }
                        s_pending[nIndex] = true;
                        s_next.Add(nIndex);
                    }
                }

                if (s_next.Count == 0)
                {
                    return;
                }

                // 先全部算完再一起標記，同一圈的格子不會互相取用
                foreach (int index in s_next)
                {
                    int x = index % width;
                    int y = index / width;
                    Vector3 sum = Vector3.zero;
                    int found = 0;
                    for (int d = 0; d < s_neighborX.Length; d++)
                    {
                        int nx = x + s_neighborX[d];
                        int ny = y + s_neighborY[d];
                        if (nx < 0 || ny < 0 || nx >= width || ny >= height)
                        {
                            continue;
                        }
                        int nIndex = ny * width + nx;
                        if (!s_assigned[nIndex])
                        {
                            continue;
                        }
                        sum += output[nIndex];
                        found++;
                    }
                    output[index] = found > 0 ? sum / found * inwardFlow : Vector3.zero;
                }

                // 掉到 cutoff 以下就不再往內推（值仍寫入，只是不當下一圈的起點）
                s_frontier.Clear();
                foreach (int index in s_next)
                {
                    s_assigned[index] = true;
                    s_pending[index] = false;
                    if (MaxChannel(output[index]) >= cutoff)
                    {
                        s_frontier.Add(index);
                    }
                }
            }
        }

        private static float MaxChannel(Vector3 value)
        {
            return Mathf.Max(value.x, Mathf.Max(value.y, value.z));
        }

        /// <summary>
        /// 牆頂格所屬的 tile 是否為實心區（實心區才會有牆頂）。
        /// </summary>
        private static bool IsSolidCell(LightingGrid grid, int wallSubdivisions, int x, int y)
        {
            int tileX = x / wallSubdivisions;
            int tileY = y / wallSubdivisions;
            return grid.Solid[tileY * grid.Subdivisions * grid.Width + tileX * grid.Subdivisions];
        }

        /// <summary>
        /// 牆頂格覆蓋到的地板子格範圍的平均光照，處理兩邊解析度不同的對位。
        /// </summary>
        private static Vector3 AverageFloorLight(
            LightingGrid grid,
            Vector3[] floorLight,
            int wallSubdivisions,
            int x,
            int y
        )
        {
            int sub = grid.Subdivisions;
            int fromX = x * sub / wallSubdivisions;
            int fromY = y * sub / wallSubdivisions;
            int toX = ((x + 1) * sub + wallSubdivisions - 1) / wallSubdivisions - 1;
            int toY = ((y + 1) * sub + wallSubdivisions - 1) / wallSubdivisions - 1;
            toX = Mathf.Max(fromX, Mathf.Min(toX, grid.Width - 1));
            toY = Mathf.Max(fromY, Mathf.Min(toY, grid.Height - 1));

            Vector3 sum = Vector3.zero;
            int count = 0;
            for (int fy = fromY; fy <= toY; fy++)
            {
                int rowStart = fy * grid.Width;
                for (int fx = fromX; fx <= toX; fx++)
                {
                    sum += floorLight[rowStart + fx];
                    count++;
                }
            }
            return sum / count;
        }
    }
}
