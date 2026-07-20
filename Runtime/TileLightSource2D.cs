using UnityEngine;

namespace Module.TileLighting
{
    /// <summary>
    /// Tile 光照系統的光源。掛在任何 GameObject 上即可，
    /// 支援次格（sub-cell）位置：移動時光場平滑滑動並自動重算。
    /// </summary>
    public class TileLightSource2D : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("光色")]
        private Color _color = Color.white;

        [SerializeField]
        [Min(0f)]
        [Tooltip("強度，1 = 標準亮度")]
        private float _intensity = 1f;

        [SerializeField]
        [Min(1f)]
        [Tooltip("有效半徑（格），光在此距離衰減到閾值")]
        private float _range = 8f;

        // 移動超過此距離（世界單位）才觸發重算，避免靜止時的浮點抖動
        private const float MovementEpsilon = 0.005f;

        private Vector3 _lastPosition;
        private bool _hasLastPosition;

        /// <summary>
        /// 光色，改變時自動觸發重算。
        /// </summary>
        public Color Color
        {
            get => _color;
            set
            {
                _color = value;
                MarkDirty();
            }
        }

        /// <summary>
        /// 強度（1 = 標準亮度），改變時自動觸發重算。
        /// </summary>
        public float Intensity
        {
            get => _intensity;
            set
            {
                _intensity = value;
                MarkDirty();
            }
        }

        /// <summary>
        /// 有效半徑（格），改變時自動觸發重算。
        /// </summary>
        public float Range
        {
            get => _range;
            set
            {
                _range = value;
                MarkDirty();
            }
        }

        /// <summary>
        /// 轉成演算法用的純資料快照。
        /// </summary>
        public LightSourceData ToData(TileLightingSystem system)
        {
            Color linear = _color.linear;
            return new LightSourceData
            {
                Position = system.WorldToCellContinuous(transform.position),
                Emission = new Vector3(linear.r, linear.g, linear.b) * _intensity,
                Range = _range,
            };
        }

        private void OnEnable()
        {
            _hasLastPosition = false;
            TileLightingSystem.RegisterSource(this);
        }

        private void OnDisable()
        {
            TileLightingSystem.UnregisterSource(this);
        }

        private void Update()
        {
            TileLightingSystem system = TileLightingSystem.Instance;
            if (system == null)
            {
                return;
            }

            // 支援次格位置：只要有實質移動就重算，光場隨位置平滑滑動
            Vector3 position = transform.position;
            if (
                !_hasLastPosition
                || (position - _lastPosition).sqrMagnitude > MovementEpsilon * MovementEpsilon
            )
            {
                _lastPosition = position;
                _hasLastPosition = true;
                system.MarkDirty();
            }
        }

        private void OnValidate()
        {
            MarkDirty();
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = _color;
            Gizmos.DrawWireSphere(transform.position, _range);
        }

        private static void MarkDirty()
        {
            if (TileLightingSystem.Instance != null)
            {
                TileLightingSystem.Instance.MarkDirty();
            }
        }
    }
}
