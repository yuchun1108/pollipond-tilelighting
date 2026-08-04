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

        private static readonly ProfilerMarker s_rebuildMarker = new("TileLighting.RebuildGrid");
        private static readonly ProfilerMarker s_propagateMarker = new("TileLighting.Propagate");
        private static readonly ProfilerMarker s_uploadMarker = new("TileLighting.UploadTexture");

        // 系統尚未 Awake 前先註冊的光源暫存區
        private static readonly List<TileLightSource2D> s_pendingSources = new();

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
        /// 註冊光源；系統尚未初始化時會先暫存，Awake 後補登。
        /// </summary>
        public static void RegisterSource(TileLightSource2D source)
        {
            if (Instance != null)
            {
                Instance.AddSource(source);
            }
            else if (!s_pendingSources.Contains(source))
            {
                s_pendingSources.Add(source);
            }
        }

        /// <summary>
        /// 註銷光源。
        /// </summary>
        public static void UnregisterSource(TileLightSource2D source)
        {
            s_pendingSources.Remove(source);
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

            foreach (TileLightSource2D source in s_pendingSources)
            {
                if (!_sources.Contains(source))
                {
                    _sources.Add(source);
                }
            }
            s_pendingSources.Clear();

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

        /// <summary>
        /// 依目前 bounds 與細分數配置貼圖與緩衝區，尺寸沒變就沿用。
        /// </summary>
        private void AllocateBuffers()
        {
            int width = _lightingSize.x * Subdivisions;
            int height = _lightingSize.y * Subdivisions;
            // 平滑漸層靠 bilinear + shader 端 Hermite；關閉時用 Point 讓每個子格是硬邊實色
            FilterMode filter = _settings.SmoothGradient ? FilterMode.Bilinear : FilterMode.Point;
            if (
                _lightTexture != null
                && _lightTexture.width == width
                && _lightTexture.height == height
            )
            {
                _lightTexture.filterMode = filter;
                return;
            }

            if (_lightTexture != null)
            {
                Destroy(_lightTexture);
            }

            // RGBAHalf：可存 >1 的 HDR 光值；linear:true 確保全程 linear 不經 sRGB 轉換
            _lightTexture = new Texture2D(width, height, TextureFormat.RGBAHalf, false, true)
            {
                name = "TileLightTexture",
                filterMode = filter,
                wrapMode = TextureWrapMode.Clamp,
            };
            _lightBuffer = new Vector3[width * height];
            _pixelBuffer = new Color[width * height];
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

            using (s_uploadMarker.Auto())
            {
                _stopwatch.Restart();
                for (int i = 0; i < _lightBuffer.Length; i++)
                {
                    Vector3 light = _lightBuffer[i];
                    _pixelBuffer[i] = new Color(light.x, light.y, light.z, 1f);
                }
                _lightTexture.SetPixels(_pixelBuffer);
                _lightTexture.Apply(false);
                _stopwatch.Stop();
                LastUploadMilliseconds = _stopwatch.Elapsed.TotalMilliseconds;
            }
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
            // 牆頂 shader 用：footprint 的世界座標 Y 位移（牆頂高度 × 格高）與受光開關
            Shader.SetGlobalVector(
                TileLightWallTopId,
                new Vector4(
                    _settings.WallTopHeight * cellSize.y,
                    _settings.LitWallTop ? 1f : 0f,
                    0f,
                    0f
                )
            );
            // 自發光補償 shader 用：系統運作中才做預除補償
            Shader.SetGlobalFloat(TileLightActiveId, 1f);
        }
    }
}
