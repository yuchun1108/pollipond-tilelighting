using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Module.TileLighting
{
    /// <summary>
    /// 把 tile 光照壓暗 pass 注入 2D Renderer 的 Renderer Feature。
    /// 掛在 Renderer2D.asset 的 Renderer Features 清單上，並指定 composite shader。
    /// 只寫入 camera color（乘法交給硬體 blend），不需要中繼貼圖。
    /// </summary>
    public class TileLightingRenderFeature : ScriptableRendererFeature
    {
        private const string ShaderName = "Hidden/TileLighting/Composite";

        [SerializeField]
        [Tooltip("TileLightingComposite.shader，序列化引用避免 build 時被剔除")]
        private Shader _shader;

        private Material _material;
        private CompositePass _pass;

        /// <summary>
        /// 建立 pass 與材質。
        /// </summary>
        public override void Create()
        {
            if (_shader == null)
            {
                _shader = Shader.Find(ShaderName);
            }
            if (_shader == null)
            {
                return;
            }

            _material = CoreUtils.CreateEngineMaterial(_shader);
            _pass = new CompositePass(_material)
            {
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents,
            };
        }

        /// <summary>
        /// 系統運作中且是 Game 相機時注入 pass。
        /// </summary>
        public override void AddRenderPasses(
            ScriptableRenderer renderer,
            ref RenderingData renderingData
        )
        {
            if (_pass == null || _material == null)
            {
                return;
            }
            if (renderingData.cameraData.cameraType != CameraType.Game)
            {
                return;
            }
            if (!TileLightingSystem.IsActive)
            {
                return;
            }
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(_material);
            _material = null;
        }

        /// <summary>
        /// 全螢幕壓暗 pass：畫一個全螢幕三角形，輸出光照乘數，
        /// 由 Blend DstColor Zero 完成 camera color 的乘法。
        /// </summary>
        private class CompositePass : ScriptableRenderPass
        {
            private class PassData
            {
                public Material Material;
            }

            private readonly Material _material;

            public CompositePass(Material material)
            {
                _material = material;
            }

            public override void RecordRenderGraph(
                RenderGraph renderGraph,
                ContextContainer frameData
            )
            {
                var resourceData = frameData.Get<UniversalResourceData>();

                using var builder = renderGraph.AddRasterRenderPass<PassData>(
                    "TileLighting Composite",
                    out PassData passData
                );
                passData.Material = _material;
                builder.SetRenderAttachment(resourceData.activeColorTexture, 0);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(
                    (PassData data, RasterGraphContext context) =>
                    {
                        context.cmd.DrawProcedural(
                            Matrix4x4.identity,
                            data.Material,
                            0,
                            MeshTopology.Triangles,
                            3,
                            1
                        );
                    }
                );
            }
        }
    }
}
