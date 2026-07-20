using System;
using UnityEditor;
using UnityEngine;

namespace Module.TileLighting.Editor
{
    /// <summary>
    /// TileLighting 複製版 shader 的材質 Inspector 基底：
    /// 以反射包裝 URP internal 的原版 shader GUI（沿用 Surface/Blend 等完整介面），
    /// 末尾追加 Tile Lighting 區塊（_Immunity 補償強度）。
    /// 若 URP 升版導致找不到原版 GUI 型別，退回預設 Inspector 並警告。
    /// </summary>
    public abstract class TileLightingClonedShaderGUI : ShaderGUI
    {
        private ShaderGUI _inner;
        private bool _innerLookupDone;

        /// <summary>
        /// 被包裝的 URP internal shader GUI 完整型別名稱。
        /// </summary>
        protected abstract string InnerTypeName { get; }

        /// <summary>
        /// 畫原版 GUI，再追加 Immunity 欄位。
        /// </summary>
        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            ShaderGUI inner = GetInner();
            if (inner != null)
            {
                inner.OnGUI(materialEditor, properties);
            }
            else
            {
                base.OnGUI(materialEditor, properties);
            }

            MaterialProperty immunity = FindProperty("_Immunity", properties, false);
            if (immunity != null)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Tile Lighting", EditorStyles.boldLabel);
                materialEditor.ShaderProperty(
                    immunity,
                    EditorGUIUtility.TrTextContent(
                        "Immunity",
                        "Tile 光照補償強度：0 = 正常被壓暗（同 URP 原版）、1 = 完全自發光、中間值 = 暗處隱約可見"
                    )
                );
            }
        }

        /// <summary>
        /// 轉發給原版 GUI 以維持 keyword / blend state 同步。
        /// </summary>
        public override void ValidateMaterial(Material material)
        {
            ShaderGUI inner = GetInner();
            if (inner != null)
            {
                inner.ValidateMaterial(material);
            }
            else
            {
                base.ValidateMaterial(material);
            }
        }

        /// <summary>
        /// 轉發給原版 GUI 以維持換 shader 時的屬性搬移邏輯。
        /// </summary>
        public override void AssignNewShaderToMaterial(
            Material material,
            Shader oldShader,
            Shader newShader
        )
        {
            ShaderGUI inner = GetInner();
            if (inner != null)
            {
                inner.AssignNewShaderToMaterial(material, oldShader, newShader);
            }
            else
            {
                base.AssignNewShaderToMaterial(material, oldShader, newShader);
            }
        }

        /// <summary>
        /// 轉發給原版 GUI。
        /// </summary>
        public override void OnClosed(Material material)
        {
            ShaderGUI inner = GetInner();
            if (inner != null)
            {
                inner.OnClosed(material);
            }
            else
            {
                base.OnClosed(material);
            }
        }

        private ShaderGUI GetInner()
        {
            if (_innerLookupDone)
            {
                return _inner;
            }
            _innerLookupDone = true;

            // BaseShaderGUI 是 URP editor assembly 裡的 public 型別，拿它定位 assembly
            Type type = typeof(BaseShaderGUI).Assembly.GetType(InnerTypeName);
            if (type != null)
            {
                _inner = (ShaderGUI)Activator.CreateInstance(type, true);
            }
            else
            {
                Debug.LogWarning(
                    $"TileLighting：找不到 URP shader GUI 型別 {InnerTypeName}（URP 版本變更？），改用預設材質 Inspector。"
                );
            }
            return _inner;
        }
    }

    /// <summary>
    /// TileLighting/Unlit 的材質 Inspector。
    /// </summary>
    public class TileLightingUnlitShaderGUI : TileLightingClonedShaderGUI
    {
        /// <inheritdoc/>
        protected override string InnerTypeName =>
            "UnityEditor.Rendering.Universal.ShaderGUI.UnlitShader";
    }

    /// <summary>
    /// TileLighting/Particles/Unlit 的材質 Inspector。
    /// </summary>
    public class TileLightingParticlesUnlitShaderGUI : TileLightingClonedShaderGUI
    {
        /// <inheritdoc/>
        protected override string InnerTypeName =>
            "UnityEditor.Rendering.Universal.ShaderGUI.ParticlesUnlitShader";
    }
}
