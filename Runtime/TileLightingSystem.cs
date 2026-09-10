using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

namespace Module.TileLighting
{
    /// <summary>
    /// Tile 光照系統核心：管理光源註冊、地圖光學屬性快取與光照貼圖，
    /// 有變動（dirty）時在 LateUpdate 重算全圖並上傳給 composite shader。
    /// 場景中放一個即可，需指定 MapSource（地圖資料來源）、Settings 與計算範圍。
    /// </summary>
    public class TileLightingSystem : MonoBehaviour
    {
        private static readonly int TileLightTexId = Shader.PropertyToID("_TileLightTex");
        private static readonly int TileLightAreaId = Shader.PropertyToID("_TileLightArea");
        private static readonly int TileLightAmbientId = Shader.PropertyToID("_TileLightAmbient");
        private static readonly int TileLightTexSizeId = Shader.PropertyToID("_TileLightTexSize");
        private static readonly int TileLightActiveId = Shader.PropertyToID("_TileLightActive");
        private static readonly int TileLightSmoothId = Shader.PropertyToID("_TileLightSmooth");
        private static readonly int TileLightWallTopId = Shader.PropertyToID("_TileLightWallTop");
        private static readonly int TileLightWallTopTexId = Shader.PropertyToID(
            "_TileLightWallTopTex"
        );
        private static readonly int TileLightWallTopTexSizeId = Shader.PropertyToID(
            "_TileLightWallTopTexSize"
        );

        private static readonly ProfilerMarker s_rebuildMarker = new("TileLighting.RebuildGrid");
        private static readonly ProfilerMarker s_propagateMarker = new("TileLighting.Propagate");
        private static readonly ProfilerMarker s_uploadMarker = new("TileLighting.UploadTexture");
        private static readonly ProfilerMarker s_wallTopMarker = new("TileLighting.WallTopLight");

        // 目前啟用中的所有光源。**不綁定任何一個 system 實例**：
        // 光源可能活得比 system 久（例如光源在不會卸載的場景裡，而 system 隨關卡場景一起重建），
        // 那時光源不會再收到 OnEnable，只能靠這份清單讓新的 system 在 Awake 補收。
        private static readonly List<TileLightSource2D> s_liveSources = new();

        [SerializeField]
        [Tooltip(
            "地圖資料來源（Tilemap 用 TilemapLightingMapSource，自製資料用 ScriptedLightingMapSource；"
                + "純 C# 實作 ITileLightingMapSource 後以 SetMapSource 注入）"
        )]
        private TileLightingMapSource _mapSource;

        [SerializeField]
        private TileLightingSettings _settings;

        [SerializeField]
        [Tooltip("光照計算範圍的中心（cell 座標）")]
        private Vector2Int _lightingCenter;

        [SerializeField]
        [Tooltip("光照計算範圍的尺寸（cell），要蓋住整張地圖")]
        private Vector2Int _lightingSize = new(100, 100);

        [SerializeField]
        [Tooltip("在畫面左上角顯示各階段耗時與重算頻率（效能除錯用）")]
        private bool _showDebugStats;

        private readonly List<TileLightSource2D> _sources = new();
        private readonly List<LightSourceData> _sourceData = new();
        private readonly LightingGrid _grid = new();
        private readonly System.Diagnostics.Stopwatch _stopwatch = new();

        // 實際使用中的地圖來源：預設取自 _mapSource，可用 SetMapSource 換成純 C# 實作
        private ITileLightingMapSource _activeMapSource;
        private bool _mapSourceSubscribed;
        private Vector3[] _lightBuffer;
        private Color[] _pixelBuffer;
        private Texture2D _lightTexture;
        private Vector3[] _wallTopBuffer;
        private Color[] _wallTopPixelBuffer;
        private Texture2D _wallTopTexture;
        private bool _lightDirty;
        private bool _gridDirty;

        /// <summary>
        /// 光照計算範圍（cell 座標），由 _lightingCenter 往兩側各展開一半的 _lightingSize。
        /// </summary>
        private BoundsInt LightingBounds =>
            new(
                _lightingCenter.x - _lightingSize.x / 2,
                _lightingCenter.y - _lightingSize.y / 2,
                0,
                _lightingSize.x,
                _lightingSize.y,
                1
            );

        /// <summary>
        /// 場景單例。
        /// </summary>
        public static TileLightingSystem Instance { get; private set; }

        /// <summary>
        /// 系統是否運作中，RenderFeature 用來決定要不要注入全螢幕壓暗 pass。
        /// 系統被 disable 時視為停用，避免畫面凍結在過期的壓暗狀態。
        /// </summary>
        public static bool IsActive =>
            Instance != null && Instance.isActiveAndEnabled && Instance._lightTexture != null;

        private int _recomputeCount;
        private int _recomputesLastSecond;
        private float _recomputeWindowStart;
        private float _smoothedDeltaTime;

        /// <summary>
        /// 最近一次全圖重算（傳播演算法）的耗時（毫秒），供效能觀察。
        /// </summary>
        public double LastComputeMilliseconds { get; private set; }

        /// <summary>
        /// 最近一次光學屬性快取重建的耗時（毫秒）。
        /// </summary>
        public double LastRebuildMilliseconds { get; private set; }

        /// <summary>
        /// 最近一次光照貼圖寫入與上傳的耗時（毫秒）。
        /// </summary>
        public double LastUploadMilliseconds { get; private set; }

        /// <summary>
        /// 註冊光源。一律記進 <see cref="s_liveSources"/>，系統存在時同時登記到系統上；
        /// 系統還沒出現、或之後被重建，都靠那份清單補回來。
        /// </summary>
        public static void RegisterSource(TileLightSource2D source)
        {
            if (source == null)
            {
                return;
            }

            if (!s_liveSources.Contains(source))
            {
                s_liveSources.Add(source);
            }

            if (Instance != null)
            {
                Instance.AddSource(source);
            }
        }

        /// <summary>
        /// 註銷光源。
        /// </summary>
        public static void UnregisterSource(TileLightSource2D source)
        {
            s_liveSources.Remove(source);
            if (Instance != null)
            {
                Instance.RemoveSource(source);
            }
        }

        /// <summary>
        /// 世界座標轉 cell 座標（轉發給 MapSource）。
        /// </summary>
        public Vector3Int WorldToCell(Vector3 worldPosition)
        {
            return _activeMapSource.WorldToCell(worldPosition);
        }

        /// <summary>
        /// 世界座標轉 cell 座標空間的連續座標（cell (i, j) 的中心是 (i + 0.5, j + 0.5)），
        /// 供光源的次格（sub-cell）位置使用（轉發給 MapSource）。
        /// </summary>
        public Vector2 WorldToCellContinuous(Vector3 worldPosition)
        {
            return _activeMapSource.WorldToCellContinuous(worldPosition);
        }

        /// <summary>
        /// 執行期切換地圖資料來源，可注入非 MonoBehaviour 的純 C# 實作
        /// （場景元件來源直接指定 Inspector 的 Map Source 欄位即可）。切換後全部重算。
        /// </summary>
        public void SetMapSource(ITileLightingMapSource mapSource)
        {
            UnsubscribeMapSource();
            _activeMapSource = mapSource;
            if (isActiveAndEnabled)
            {
                SubscribeMapSource();
            }
            NotifyMapChanged();
        }

        /// <summary>
        /// 標記光照需要重算（光源增刪移動、參數變更時呼叫），同幀多次呼叫只會重算一次。
        /// </summary>
        public void MarkDirty()
        {
            _lightDirty = true;
        }

        /// <summary>
        /// 地圖內容變更時呼叫，會重建光學屬性快取再重算光照。
        /// Tilemap 來源在 Editor 用 Tile Palette 畫會自動觸發；
        /// runtime 用程式改地圖資料時由 MapSource 或使用端呼叫。
        /// </summary>
        public void NotifyMapChanged()
        {
            _gridDirty = true;
            _lightDirty = true;
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Debug.LogWarning(
                    "TileLighting：場景中有多個 TileLightingSystem，後建立者會覆蓋前者。",
                    this
                );
            }
            Instance = this;
            if (_activeMapSource == null && _mapSource != null)
            {
                _activeMapSource = _mapSource;
            }
            AllocateBuffers();

            // **不能清掉 s_liveSources**：光源只在 OnEnable 註冊一次，
            // 系統被重建時（例如關卡場景卸載後重載）它不會再註冊，下一個系統還要靠這份清單。
            foreach (TileLightSource2D source in s_liveSources)
            {
                if (source != null && !_sources.Contains(source))
                {
                    _sources.Add(source);
                }
            }

            _gridDirty = true;
            _lightDirty = true;
        }

        private void OnEnable()
        {
            if (_activeMapSource == null && _mapSource != null)
            {
                _activeMapSource = _mapSource;
            }
            SubscribeMapSource();
            if (_settings != null)
            {
                _settings.Changed += OnSettingsChanged;
            }
            // disable 期間可能漏接地圖 / 設定變更通知，重新啟用時保守全部重算
            NotifyMapChanged();
        }

        private void OnDisable()
        {
            UnsubscribeMapSource();
            if (_settings != null)
            {
                _settings.Changed -= OnSettingsChanged;
            }
            // 告知補償 shader 系統暫停，避免除以過期的光照值；
            // RenderFeature 同時依 IsActive 停止注入壓暗 pass
            Shader.SetGlobalFloat(TileLightActiveId, 0f);
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
            if (_lightTexture != null)
            {
                Destroy(_lightTexture);
            }
            if (_wallTopTexture != null)
            {
                Destroy(_wallTopTexture);
            }
        }

        private void SubscribeMapSource()
        {
            if (!_mapSourceSubscribed && _activeMapSource != null)
            {
                _activeMapSource.MapChanged += NotifyMapChanged;
                _mapSourceSubscribed = true;
            }
        }

        private void UnsubscribeMapSource()
        {
            if (_mapSourceSubscribed && _activeMapSource != null)
            {
                _activeMapSource.MapChanged -= NotifyMapChanged;
                _mapSourceSubscribed = false;
            }
        }

        private void LateUpdate()
        {
            // MonoBehaviour 型的 MapSource 被銷毀時 interface 參考不會是 null，
            // 而且它依賴的 Tilemap/Grid 也可能先失效，兩者都由 IsValid 一併判斷。
            if (_activeMapSource == null || !_activeMapSource.IsValid)
            {
                return;
            }

            if (_gridDirty)
            {
                using (s_rebuildMarker.Auto())
                {
                    _stopwatch.Restart();
                    AllocateBuffers();
                    _grid.Rebuild(_activeMapSource, LightingBounds, Subdivisions);
                    _stopwatch.Stop();
                    LastRebuildMilliseconds = _stopwatch.Elapsed.TotalMilliseconds;
                }
                _gridDirty = false;
            }

            if (_lightDirty)
            {
                Recompute();
                _lightDirty = false;
                _recomputeCount++;
            }

            // 統計每秒重算次數與平滑 FPS（除錯顯示用）
            _smoothedDeltaTime = Mathf.Lerp(_smoothedDeltaTime, Time.unscaledDeltaTime, 0.05f);
            if (Time.unscaledTime - _recomputeWindowStart >= 1f)
            {
                _recomputesLastSecond = _recomputeCount;
                _recomputeCount = 0;
                _recomputeWindowStart = Time.unscaledTime;
            }

            UploadShaderGlobals();
        }

        private void OnGUI()
        {
            if (!_showDebugStats)
            {
                return;
            }
            float fps = _smoothedDeltaTime > 0f ? 1f / _smoothedDeltaTime : 0f;
            GUI.Label(
                new Rect(10, 10, 460, 100),
                $"FPS {fps:F0}（不鎖幀時會衝到數百以上 = GPU 全速跑）\n"
                    + $"TileLighting  重算 {_recomputesLastSecond} 次/秒（靜止時應為 0）\n"
                    + $"Propagate {LastComputeMilliseconds:F2} ms | Upload {LastUploadMilliseconds:F2} ms | "
                    + $"Rebuild {LastRebuildMilliseconds:F2} ms\n"
                    + $"範圍 {_lightingSize.x}x{_lightingSize.y}，光源 {_sources.Count} 個"
            );
        }

        private void OnValidate()
        {
            // Inspector 改 bounds 或引用時重建（僅 Play 中有效）
            if (Application.isPlaying && _lightTexture != null)
            {
                NotifyMapChanged();
            }
        }

        private void AddSource(TileLightSource2D source)
        {
            if (!_sources.Contains(source))
            {
                _sources.Add(source);
                MarkDirty();
            }
        }

        private void RemoveSource(TileLightSource2D source)
        {
            if (_sources.Remove(source))
            {
                MarkDirty();
            }
        }

        private void OnSettingsChanged()
        {
            // 細分數或傳播參數可能變了，重配置緩衝並全部重算
            NotifyMapChanged();
        }

        // 每 tile 細分數（來自 Settings，夾在合理範圍）
        private int Subdivisions => Mathf.Clamp(_settings.TextureSubdivisions, 1, 4);

        // 牆頂每 tile 細分數，與地板各自獨立
        private int WallTopSubdivisions => Mathf.Clamp(_settings.WallTopSubdivisions, 1, 4);

        /// <summary>
        /// 依目前 bounds 與細分數配置貼圖與緩衝區，尺寸沒變就沿用。
        /// </summary>
        private void AllocateBuffers()
        {
            AllocateLightTexture(
                "TileLightTexture",
                Subdivisions,
                _settings.SmoothGradient,
                ref _lightTexture,
                ref _lightBuffer,
                ref _pixelBuffer
            );
            AllocateLightTexture(
                "TileLightWallTopTexture",
                WallTopSubdivisions,
                _settings.WallTopSmoothGradient,
                ref _wallTopTexture,
                ref _wallTopBuffer,
                ref _wallTopPixelBuffer
            );
        }

        /// <summary>
        /// 依細分數配置一張光照貼圖與對應緩衝區，尺寸沒變就只更新 filter mode。
        /// </summary>
        private void AllocateLightTexture(
            string textureName,
            int subdivisions,
            bool smooth,
            ref Texture2D texture,
            ref Vector3[] lightBuffer,
            ref Color[] pixelBuffer
        )
        {
            int width = _lightingSize.x * subdivisions;
            int height = _lightingSize.y * subdivisions;
            // 平滑漸層靠 bilinear + shader 端 Hermite；關閉時用 Point 讓每個子格是硬邊實色
            FilterMode filter = smooth ? FilterMode.Bilinear : FilterMode.Point;
            if (texture != null && texture.width == width && texture.height == height)
            {
                texture.filterMode = filter;
                return;
            }

            if (texture != null)
            {
                Destroy(texture);
            }

            // RGBAHalf：可存 >1 的 HDR 光值；linear:true 確保全程 linear 不經 sRGB 轉換
            texture = new Texture2D(width, height, TextureFormat.RGBAHalf, false, true)
            {
                name = textureName,
                filterMode = filter,
                wrapMode = TextureWrapMode.Clamp,
            };
            lightBuffer = new Vector3[width * height];
            pixelBuffer = new Color[width * height];
        }

        /// <summary>
        /// 全圖重算光照並寫入光照貼圖。
        /// </summary>
        private void Recompute()
        {
            _sourceData.Clear();
            foreach (TileLightSource2D source in _sources)
            {
                if (source != null && source.isActiveAndEnabled)
                {
                    _sourceData.Add(source.ToData(this));
                }
            }

            using (s_propagateMarker.Auto())
            {
                _stopwatch.Restart();
                LightPropagator.Compute(_grid, _sourceData, _settings, _lightBuffer);
                _stopwatch.Stop();
                LastComputeMilliseconds = _stopwatch.Elapsed.TotalMilliseconds;
            }

            if (_settings.LitWallTop)
            {
                using (s_wallTopMarker.Auto())
                {
                    WallTopLightBuilder.Build(
                        _grid,
                        _lightBuffer,
                        WallTopSubdivisions,
                        _settings.WallTopInwardFlow,
                        _settings.CutoffThreshold,
                        _wallTopBuffer
                    );
                }
            }

            using (s_uploadMarker.Auto())
            {
                _stopwatch.Restart();
                WriteTexture(_lightBuffer, _pixelBuffer, _lightTexture);
                if (_settings.LitWallTop)
                {
                    WriteTexture(_wallTopBuffer, _wallTopPixelBuffer, _wallTopTexture);
                }
                _stopwatch.Stop();
                LastUploadMilliseconds = _stopwatch.Elapsed.TotalMilliseconds;
            }
        }

        /// <summary>
        /// 把光照緩衝寫進貼圖。
        /// </summary>
        private static void WriteTexture(
            Vector3[] lightBuffer,
            Color[] pixelBuffer,
            Texture2D texture
        )
        {
            for (int i = 0; i < lightBuffer.Length; i++)
            {
                Vector3 light = lightBuffer[i];
                pixelBuffer[i] = new Color(light.x, light.y, light.z, 1f);
            }
            texture.SetPixels(pixelBuffer);
            texture.Apply(false);
        }

        /// <summary>
        /// 上傳光照貼圖與範圍參數給 composite shader。
        /// </summary>
        private void UploadShaderGlobals()
        {
            int width = _lightingSize.x * Subdivisions;
            int height = _lightingSize.y * Subdivisions;
            BoundsInt bounds = LightingBounds;
            Vector3 worldMin = _activeMapSource.CellToWorld(
                new Vector3Int(bounds.xMin, bounds.yMin, 0)
            );
            Vector2 cellSize = _activeMapSource.CellSize;
            // 世界尺寸以 tile 數計（width/height 是貼圖像素數 = tile 數 × 細分數）
            float worldWidth = cellSize.x * _lightingSize.x;
            float worldHeight = cellSize.y * _lightingSize.y;

            Shader.SetGlobalTexture(TileLightTexId, _lightTexture);
            Shader.SetGlobalVector(
                TileLightAreaId,
                new Vector4(worldMin.x, worldMin.y, 1f / worldWidth, 1f / worldHeight)
            );
            Color ambient = _settings.AmbientColor.linear;
            Shader.SetGlobalVector(
                TileLightAmbientId,
                new Vector4(ambient.r, ambient.g, ambient.b, 0f)
            );
            Shader.SetGlobalVector(
                TileLightTexSizeId,
                new Vector4(width, height, 1f / width, 1f / height)
            );
            Shader.SetGlobalFloat(TileLightSmoothId, _settings.SmoothGradient ? 1f : 0f);
            // 牆頂 shader 用：對回 footprint 的世界座標 Y 位移、受光開關、平滑開關
            Shader.SetGlobalVector(
                TileLightWallTopId,
                new Vector4(
                    _settings.WallTopHeight * cellSize.y,
                    _settings.LitWallTop ? 1f : 0f,
                    _settings.WallTopSmoothGradient ? 1f : 0f,
                    0f
                )
            );
            int wallTopWidth = _lightingSize.x * WallTopSubdivisions;
            int wallTopHeight = _lightingSize.y * WallTopSubdivisions;
            Shader.SetGlobalTexture(TileLightWallTopTexId, _wallTopTexture);
            Shader.SetGlobalVector(
                TileLightWallTopTexSizeId,
                new Vector4(wallTopWidth, wallTopHeight, 1f / wallTopWidth, 1f / wallTopHeight)
            );
            // 自發光補償 shader 用：系統運作中才做預除補償
            Shader.SetGlobalFloat(TileLightActiveId, 1f);
        }
    }
}
