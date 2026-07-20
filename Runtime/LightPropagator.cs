using System.Collections.Generic;
using UnityEngine;

namespace Module.TileLighting
{
    /// <summary>
    /// 單一光源的純資料快照，供 LightPropagator 使用。
    /// </summary>
    public struct LightSourceData
    {
        /// <summary>
        /// 光源位置（cell 座標空間的連續座標，cell (i, j) 的中心是 (i + 0.5, j + 0.5)），
        /// 支援次格（sub-cell）位置，光場會隨位置平滑移動。
        /// </summary>
        public Vector2 Position;

        /// <summary>發光顏色 × 強度（linear RGB）。</summary>
        public Vector3 Emission;

        /// <summary>有效半徑（格），光在此距離恰好衰減到 CutoffThreshold。</summary>
        public float Range;
    }

    /// <summary>
    /// Tile 光傳播演算法：每光源 BFS 泛洪、逐格指數衰減、牆吸光遮蔽，
    /// 再把被照亮的有色地板當次級光源做 N 輪反彈（color bleeding）。
    /// 純資料運算，不碰任何場景物件，多光源在 linear space 相加。
    /// </summary>
    public static class LightPropagator
    {
        private const float Epsilon = 1e-4f;
        private const float DiagonalDistance = 1.41421356f;
        private const float BounceSeedThreshold = 0.02f;

        /// <summary>透光率高於此值的格子視為地板（可反彈、可讓斜角傳播通過），以下視為牆。</summary>
        public const float FloorTransmittance = 0.5f;

        /// <summary>
        /// 地板 / 牆的統一判斷：所有邊界比較都走這裡，恰好等於閾值時歸類為地板。
        /// </summary>
        public static bool IsFloor(float transmittance)
        {
            return transmittance >= FloorTransmittance;
        }

        // 前 4 個是正交方向、後 4 個是對角方向
        private static readonly int[] NeighborX = { 1, -1, 0, 0, 1, 1, -1, -1 };
        private static readonly int[] NeighborY = { 0, 0, 1, -1, 1, -1, 1, -1 };

        private static Vector3[] s_work = System.Array.Empty<Vector3>();
        private static Vector3[] s_incident = System.Array.Empty<Vector3>();
        private static readonly Queue<int> s_queue = new();

        /// <summary>
        /// 計算全圖光照（直接光 + 反彈），結果寫進 result（linear RGB，index = y * Width + x）。
        /// result 長度必須等於 grid.CellCount。
        /// </summary>
        public static void Compute(
            LightingGrid grid,
            IReadOnlyList<LightSourceData> sources,
            TileLightingSettings settings,
            Vector3[] result
        )
        {
            int count = grid.CellCount;
            EnsureCapacity(count);
            System.Array.Clear(result, 0, count);

            // 直接光：每光源獨立泛洪，結果 linear 相加
            for (int i = 0; i < sources.Count; i++)
            {
                LightSourceData source = sources[i];
                float maxChannel = MaxChannel(source.Emission);
                if (maxChannel <= settings.CutoffThreshold)
                {
                    continue;
                }

                // 換算成子格座標，光源所在子格必須在範圍內
                int sub = grid.Subdivisions;
                var local = new Vector2(
                    (source.Position.x - grid.OriginCell.x) * sub,
                    (source.Position.y - grid.OriginCell.y) * sub
                );
                int containX = Mathf.FloorToInt(local.x);
                int containY = Mathf.FloorToInt(local.y);
                if (
                    containX < 0
                    || containX >= grid.Width
                    || containY < 0
                    || containY >= grid.Height
                )
                {
                    continue;
                }

                // 由 range 反推每「子格」衰減係數，保證在 range（tile）處恰好衰減到 cutoff
                float stepAtten = Mathf.Pow(
                    settings.CutoffThreshold / maxChannel,
                    1f / (Mathf.Max(source.Range, 1f) * sub)
                );

                // 泛洪內部用更低的截止值多流一段，讓 soft knee 扣除後的邊緣不留殘階
                float floodCutoff = settings.CutoffThreshold * 0.5f;

                // 光最遠只能傳到「亮度衰減至 floodCutoff」的 octile 距離（遮蔽只會更近），
                // 由 stepAtten 定義反推：reach = range × sub × ln(floodCutoff/max) / ln(cutoff/max)，
                // 清除與後續掃描都限制在此 bbox 內，避免每光源掃全圖
                float reach =
                    Mathf.Max(source.Range, 1f)
                    * sub
                    * (
                        Mathf.Log(floodCutoff / maxChannel)
                        / Mathf.Log(settings.CutoffThreshold / maxChannel)
                    );
                // +2：涵蓋種子視窗（±1 子格）與光源在格內的次格偏移
                int margin = Mathf.CeilToInt(reach) + 2;
                int minX = Mathf.Max(0, containX - margin);
                int maxX = Mathf.Min(grid.Width - 1, containX + margin);
                int minY = Mathf.Max(0, containY - margin);
                int maxY = Mathf.Min(grid.Height - 1, containY + margin);

                for (int y = minY; y <= maxY; y++)
                {
                    System.Array.Clear(s_work, y * grid.Width + minX, maxX - minX + 1);
                }
                s_queue.Clear();

                // 次格位置：把光源攤成所在子格周圍 3x3 的種子，種子值 = 發光量 × atten^(到光源實際位置的距離)。
                // 距離用與 8 方向泛洪一致的 octile 度量（max + 0.414 × min），
                // 種子與傳播才會無縫銜接（atten^(a+b) = atten^a × atten^b），
                // 光場隨位置連續滑動、種子視窗移動時不會跳動。
                // 視窗只深入相鄰格 1 子格，光貼牆時最多照亮牆的表面子格、不會穿牆。
                for (int oy = -1; oy <= 1; oy++)
                {
                    for (int ox = -1; ox <= 1; ox++)
                    {
                        int cx = containX + ox;
                        int cy = containY + oy;
                        if (cx < 0 || cx >= grid.Width || cy < 0 || cy >= grid.Height)
                        {
                            continue;
                        }
                        float distance = OctileDistance(
                            Mathf.Abs(cx + 0.5f - local.x),
                            Mathf.Abs(cy + 0.5f - local.y)
                        );
                        Vector3 seed = source.Emission * Mathf.Pow(stepAtten, distance);
                        if (MaxChannel(seed) < floodCutoff)
                        {
                            continue;
                        }
                        int seedIndex = cy * grid.Width + cx;
                        s_work[seedIndex] = Vector3.Max(s_work[seedIndex], seed);
                        s_queue.Enqueue(seedIndex);
                    }
                }

                // 只有光源所在格不擋自己的光，其他種子格（可能是牆）照常吸光
                Flood(grid, settings, stepAtten, containY * grid.Width + containX, floodCutoff);
                AddDirectLight(result, grid, settings, local, stepAtten, minX, minY, maxX, maxY);
            }

            // 反彈光：被照亮的有色地板當次級光源，一輪 multi-source 泛洪
            if (settings.BounceCount > 0)
            {
                System.Array.Copy(result, s_incident, count);
                for (int bounce = 0; bounce < settings.BounceCount; bounce++)
                {
                    System.Array.Clear(s_work, 0, count);
                    s_queue.Clear();
                    bool anySeed = false;
                    for (int i = 0; i < count; i++)
                    {
                        if (!IsFloor(grid.Transmittance[i]))
                        {
                            continue;
                        }
                        Vector3 emission =
                            Vector3.Scale(s_incident[i], grid.Albedo[i]) * settings.BounceStrength;
                        if (MaxChannel(emission) < BounceSeedThreshold)
                        {
                            continue;
                        }
                        s_work[i] = emission;
                        s_queue.Enqueue(i);
                        anySeed = true;
                    }

                    if (!anySeed)
                    {
                        break;
                    }

                    // BounceFalloff 定義為「每 tile」衰減，換算成每子格
                    float bounceStepAtten = Mathf.Pow(
                        settings.BounceFalloff,
                        1f / grid.Subdivisions
                    );
                    Flood(grid, settings, bounceStepAtten, -1, settings.CutoffThreshold);
                    AddSoftened(result, s_work, count, settings.CutoffThreshold);
                    System.Array.Copy(s_work, s_incident, count);
                }
            }

            ProjectCeilingDisplay(grid, result);
            FillWallFaces(grid, result);
        }

        /// <summary>
        /// 天花板顯示位移：天花板是高度 1 的牆頂，斜投影下繪製位置比實體方塊
        /// （footprint，南邊一格）北移一格，所以天花板螢幕格顯示的光照改複製
        /// footprint 的地面光照，漏光圖樣因此比地面上的位置北移一格（考慮 3D 的漏光）。
        /// 細分 1 無法呈現格內漸層，改為天花板完全不受光（歸零），
        /// 漏光靠貼圖平滑取樣在天花板格內形成、不會越到另一側。
        /// </summary>
        private static void ProjectCeilingDisplay(LightingGrid grid, Vector3[] result)
        {
            if (!grid.HasCeiling)
            {
                return;
            }

            int sub = grid.Subdivisions;
            int width = grid.Width;
            int tileWidth = grid.TileWidth;
            int tileHeight = grid.TileHeight;
            bool[] ceiling = grid.TileCeiling;

            if (sub <= 1)
            {
                for (int tileY = 0; tileY < tileHeight; tileY++)
                {
                    for (int tileX = 0; tileX < tileWidth; tileX++)
                    {
                        if (ceiling[tileY * tileWidth + tileX])
                        {
                            result[tileY * width + tileX] = Vector3.zero;
                        }
                    }
                }
                return;
            }

            // 由北往南處理，footprint 的原始值才不會先被上一列天花板的複製覆寫
            for (int tileY = tileHeight - 1; tileY >= 0; tileY--)
            {
                for (int tileX = 0; tileX < tileWidth; tileX++)
                {
                    if (!ceiling[tileY * tileWidth + tileX])
                    {
                        continue;
                    }
                    for (int subY = 0; subY < sub; subY++)
                    {
                        int dst = (tileY * sub + subY) * width + tileX * sub;
                        if (tileY == 0)
                        {
                            for (int subX = 0; subX < sub; subX++)
                            {
                                result[dst + subX] = Vector3.zero;
                            }
                        }
                        else
                        {
                            System.Array.Copy(result, dst - sub * width, result, dst, sub);
                        }
                    }
                }
            }

            // 1 格厚牆的牆面格（螢幕不是天花板的遮光格、上方螢幕格是天花板、
            // 地面平面北鄰是地板）：北面 rim 已搬到上方天花板顯示，
            // 從牆面格頂端清掉，避免牆面出現一條背光亮線；
            // 南面有受光時稍後 FillWallFaces 會用南面值補滿
            float[] transmittance = grid.Transmittance;
            for (int tileY = 0; tileY < tileHeight - 1; tileY++)
            {
                for (int tileX = 0; tileX < tileWidth; tileX++)
                {
                    if (ceiling[tileY * tileWidth + tileX])
                    {
                        continue;
                    }
                    if (!ceiling[(tileY + 1) * tileWidth + tileX])
                    {
                        continue;
                    }
                    int baseIndex = tileY * sub * width + tileX * sub;
                    if (IsFloor(transmittance[baseIndex]))
                    {
                        continue;
                    }
                    int northIndex = (tileY + 1) * sub * width + tileX * sub;
                    if (!IsFloor(transmittance[northIndex]))
                    {
                        continue;
                    }
                    int topRowStart = (tileY * sub + sub - 1) * width + tileX * sub;
                    for (int subX = 0; subX < sub; subX++)
                    {
                        result[topRowStart + subX] = Vector3.zero;
                    }
                }
            }
        }

        /// <summary>
        /// 牆面直向補滿：面朝南的牆表面子格（南鄰透光）把光值往上複製滿整個牆 tile，
        /// 讓牆立面上下均勻受光（3D 想像：燈高 0.5 時，高度 1 的立面照度近乎均勻）。
        /// 需在 ProjectCeilingDisplay 之後執行：天花板顯示複製要用補滿前的原始值，
        /// 牆面格被清掉的北面 rim 也靠這裡用南面值補回。
        /// </summary>
        private static void FillWallFaces(LightingGrid grid, Vector3[] result)
        {
            int sub = grid.Subdivisions;
            if (sub <= 1)
            {
                return;
            }

            int width = grid.Width;
            int height = grid.Height;
            float[] transmittance = grid.Transmittance;
            for (int y = sub; y < height; y += sub)
            {
                // 表面子格必在 tile 底端子格列，只掃這些列
                for (int x = 0; x < width; x++)
                {
                    int index = y * width + x;
                    if (IsFloor(transmittance[index]))
                    {
                        continue;
                    }
                    if (!IsFloor(transmittance[index - width]))
                    {
                        continue;
                    }
                    Vector3 surface = result[index];
                    if (surface.x <= 0f && surface.y <= 0f && surface.z <= 0f)
                    {
                        continue;
                    }
                    for (int k = 1; k < sub && y + k < height; k++)
                    {
                        int upper = index + k * width;
                        result[upper] = Vector3.Max(result[upper], surface);
                    }
                }
            }
        }

        /// <summary>
        /// 對 s_work 做泛洪鬆弛：光往 8 方向擴散，衰減乘「出發格」的透光率，
        /// 所以牆面會受光但光穿不過去。sourceIndex 是光源起點格（不擋自己的光），無則傳 -1。
        /// </summary>
        private static void Flood(
            LightingGrid grid,
            TileLightingSettings settings,
            float stepAtten,
            int sourceIndex,
            float cutoff
        )
        {
            int width = grid.Width;
            int height = grid.Height;
            float attenDiagonal = Mathf.Pow(stepAtten, DiagonalDistance);
            bool blockDiagonalLeak = settings.BlockDiagonalLeak;
            float[] transmittance = grid.Transmittance;

            while (s_queue.Count > 0)
            {
                int index = s_queue.Dequeue();
                Vector3 value = s_work[index];
                float outTransmit = index == sourceIndex ? 1f : transmittance[index];
                if (outTransmit <= 0f)
                {
                    continue;
                }

                int x = index % width;
                int y = index / width;

                for (int dir = 0; dir < 8; dir++)
                {
                    int nx = x + NeighborX[dir];
                    int ny = y + NeighborY[dir];
                    if (nx < 0 || nx >= width || ny < 0 || ny >= height)
                    {
                        continue;
                    }

                    bool diagonal = dir >= 4;
                    if (diagonal && blockDiagonalLeak)
                    {
                        // 兩個共享的正交鄰格至少一格要透光，避免光穿過斜角牆縫
                        float side1 = transmittance[y * width + nx];
                        float side2 = transmittance[ny * width + x];
                        if (!IsFloor(side1) && !IsFloor(side2))
                        {
                            continue;
                        }
                    }

                    Vector3 candidate =
                        value * (outTransmit * (diagonal ? attenDiagonal : stepAtten));
                    if (MaxChannel(candidate) < cutoff)
                    {
                        continue;
                    }

                    int neighborIndex = ny * width + nx;
                    Vector3 current = s_work[neighborIndex];
                    if (
                        candidate.x > current.x + Epsilon
                        || candidate.y > current.y + Epsilon
                        || candidate.z > current.z + Epsilon
                    )
                    {
                        s_work[neighborIndex] = Vector3.Max(current, candidate);
                        s_queue.Enqueue(neighborIndex);
                    }
                }
            }
        }

        private static void EnsureCapacity(int count)
        {
            if (s_work.Length < count)
            {
                s_work = new Vector3[count];
                s_incident = new Vector3[count];
            }
        }

        /// <summary>
        /// 把泛洪結果做 soft knee（整體下移 cutoff 再歸零，保色相）後累加進 target，
        /// 讓光在截止邊界平滑降到 0 而非截斷。
        /// </summary>
        private static void AddSoftened(Vector3[] target, Vector3[] source, int count, float cutoff)
        {
            for (int i = 0; i < count; i++)
            {
                Vector3 value = source[i];
                float maxChannel = MaxChannel(value);
                if (maxChannel <= cutoff)
                {
                    continue;
                }
                target[i] += value * ((maxChannel - cutoff) / maxChannel);
            }
        }

        // 牆面直射加亮的視線檢查：射線數（扇形取樣成 0~1 半影值）與光源端的橫向散布（子格）
        private const int WallBoostRayCount = 5;
        private const float WallBoostRaySpread = 0.6f;

        /// <summary>
        /// 把單一光源的泛洪結果做兩項修飾後累加進 result（只掃光源 reach 的 bbox 範圍）：
        /// 1. 圓化補正——octile 度量會讓 8 個軸向偏亮（八角星形），每格乘上
        ///    atten^(歐氏 − octile)，開闊處恰好還原成正圓的歐氏衰減，遮蔽繞路的額外衰減保留。
        /// 2. 牆面直射加亮——模擬 3D 中垂直牆面正對光源的受光角度：
        ///    facing 用牆面法線與朝光方向的內積，再以視線檢查（LOS raycast）判斷是否被直接照射，
        ///    被遮住（繞牆、柱子陰影）的牆維持原亮度。
        /// </summary>
        private static void AddDirectLight(
            Vector3[] result,
            LightingGrid grid,
            TileLightingSettings settings,
            Vector2 local,
            float stepAtten,
            int minX,
            int minY,
            int maxX,
            int maxY
        )
        {
            int width = grid.Width;
            float wallBoost = settings.WallDirectBoost;
            for (int y = minY; y <= maxY; y++)
            {
                int rowStart = y * width;
                for (int x = minX; x <= maxX; x++)
                {
                    int i = rowStart + x;
                    Vector3 value = s_work[i];
                    if (value.x <= 0f && value.y <= 0f && value.z <= 0f)
                    {
                        continue;
                    }
                    float dx = x + 0.5f - local.x;
                    float dy = y + 0.5f - local.y;
                    float euclid = Mathf.Sqrt(dx * dx + dy * dy);
                    float octile = OctileDistance(Mathf.Abs(dx), Mathf.Abs(dy));
                    Vector3 corrected = value * Mathf.Pow(stepAtten, euclid - octile);

                    // Soft knee：整體下移 cutoff 再歸零（保色相），亮度在 Range 處平滑降到 0 而非截斷
                    float maxChannel = MaxChannel(corrected);
                    if (maxChannel <= settings.CutoffThreshold)
                    {
                        continue;
                    }
                    corrected *= (maxChannel - settings.CutoffThreshold) / maxChannel;

                    if (wallBoost > 0f && euclid > 0.001f && !IsFloor(grid.Transmittance[i]))
                    {
                        Vector2 normal = grid.Normal[i];
                        // (dx, dy) 是光源指向此格的向量，朝光方向取負
                        float facing = (normal.x * -dx + normal.y * -dy) / euclid;
                        if (facing > 0f)
                        {
                            float visibility = ComputeVisibility(grid, x + 0.5f, y + 0.5f, local);
                            if (visibility > 0f)
                            {
                                corrected *= 1f + wallBoost * facing * visibility;
                            }
                        }
                    }

                    result[i] += corrected;
                }
            }
        }

        /// <summary>
        /// 牆面到光源的視線檢查：朝光源打 WallBoostRayCount 條扇形射線
        /// （光源端橫向散布 ±WallBoostRaySpread 子格），回傳通暢比例 0~1 作為半影值。
        /// 起點前 0.75 子格不檢查（先離開牆自己），光源端 0.75 子格也不檢查（光可能貼牆）。
        /// </summary>
        private static float ComputeVisibility(
            LightingGrid grid,
            float startX,
            float startY,
            Vector2 light
        )
        {
            float dirX = light.x - startX;
            float dirY = light.y - startY;
            float length = Mathf.Sqrt(dirX * dirX + dirY * dirY);
            if (length < 1.5f)
            {
                // 光源就貼在牆邊，視為直射
                return 1f;
            }

            // 垂直於視線的方向，供扇形散布
            float perpX = -dirY / length;
            float perpY = dirX / length;

            int width = grid.Width;
            int height = grid.Height;
            int visibleCount = 0;
            for (int ray = 0; ray < WallBoostRayCount; ray++)
            {
                float spread =
                    (ray / (float)(WallBoostRayCount - 1) * 2f - 1f) * WallBoostRaySpread;
                float targetX = light.x + perpX * spread;
                float targetY = light.y + perpY * spread;
                float rayDirX = targetX - startX;
                float rayDirY = targetY - startY;
                float rayLength = Mathf.Sqrt(rayDirX * rayDirX + rayDirY * rayDirY);
                rayDirX /= rayLength;
                rayDirY /= rayLength;

                bool blocked = false;
                for (float d = 0.75f; d < rayLength - 0.75f; d += 0.45f)
                {
                    int cx = Mathf.FloorToInt(startX + rayDirX * d);
                    int cy = Mathf.FloorToInt(startY + rayDirY * d);
                    if (cx < 0 || cx >= width || cy < 0 || cy >= height)
                    {
                        blocked = true;
                        break;
                    }
                    if (!IsFloor(grid.Transmittance[cy * width + cx]))
                    {
                        blocked = true;
                        break;
                    }
                }
                if (!blocked)
                {
                    visibleCount++;
                }
            }
            return visibleCount / (float)WallBoostRayCount;
        }

        private static float MaxChannel(Vector3 value)
        {
            return Mathf.Max(value.x, Mathf.Max(value.y, value.z));
        }

        /// <summary>
        /// 8 方向網格的 octile 距離：直走 1、斜走 1.414 所能達到的最短路徑長。
        /// </summary>
        private static float OctileDistance(float dx, float dy)
        {
            float max = Mathf.Max(dx, dy);
            float min = Mathf.Min(dx, dy);
            return max + (DiagonalDistance - 1f) * min;
        }
    }
}
