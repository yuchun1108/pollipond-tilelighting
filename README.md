# Tile Lighting — Tile-Based 光傳播系統

Core Keeper 風格的 2D tile 光照：光在格子間泛洪擴散、逐格衰減、牆吸光遮蔽，
有色地板反彈染色（color bleeding），渲染為平滑漸層。
架構、設計決策與已知限制見 [HANDOFF.md](HANDOFF.md)。

## 快速開始

若要使用內附場景，請在 **Window > Package Manager > Tile Lighting > Samples**
匯入 **Demo**；Unity 會將內容複製到專案的 `Assets/Samples/Tile Lighting/0.1.0/Demo`。

1. 2D Renderer asset 加 **Tile Lighting Render Feature**（見下表「手動掛 RenderFeature」）。
2. **Create > Tile Lighting > Settings** 建立設定資產（環境光、反彈與傳播參數）。
3. 場景放 `TilemapLightingMapSource`，指定三層 Tilemap，並在它的 **Tile Entries**
   填牆與地板的光學屬性。
4. 場景放 `TileLightingSystem`：指定 Settings、**Map Source**（上一步的元件）
   與 **Lighting Bounds**（要蓋住整張地圖）。
5. 任意 GameObject 掛 `TileLightSource2D` 當光源，按 Play。

Tilemap 分三層（由下而上）：**Ground** 地板、**Wall** 牆正面（南鄰是地板的牆格，
玩家看得到的立面、會被光照亮）、**Ceiling** 天花板（黑色不透光的牆頂）。
查光學屬性的優先序：Ceiling > Wall > Ground。

**畫地圖時注意**：牆正面的上面一定要有天花板、天花板的下面一格一定是牆。
畫出「面朝南的 1 格厚牆、北側直接是地板」會漏光。
天花板視為高度 1 的牆頂（繪製位置比實體方塊北移一格），所以最北列天花板
與北側房間最南列地板重疊的格子是可通行地板，光源放在那裡會正常發光。

## 想做什麼，去哪裡改

| 想做的事 | 操作 |
|---|---|
| **加新光源** | 任意 GameObject 加 `TileLightSource2D` 元件，調 Color / Intensity / Range（單位：格）。Play 中拖動時光場平滑跟隨 |
| **標記某 tile 是牆** | `TilemapLightingMapSource` 的 **Tile Entries** 加一行，指定 tile、Transmittance 拉到 0 |
| **半透光材質（玻璃）** | 同上，Transmittance 設 0.3~0.7 |
| **調地板反光顏色** | 該 tile entry 的 **Albedo**（反彈光 = 入射光 × Albedo） |
| **環境暗度 / 夜色** | Settings 的 **Ambient Color**（黑 = 全黑洞穴、深藍 = 夜晚） |
| **反彈光** | Settings 的 **Bounce Count**（0 = 關）、**Bounce Strength**（強度）、**Bounce Falloff**（擴散距離） |
| **光照解析度** | Settings 的 **Texture Subdivisions**（每 tile 細分數 1~4，預設 2）：越高漸層越細、光源移動越平滑，成本 ×n² |
| **牆面直射加亮** | Settings 的 **Wall Direct Boost**（0~2，預設 0.8）：被直接照射的牆面加亮。0 = 關閉 |
| **換地圖 / 擴大範圍** | `TilemapLightingMapSource` 上換 Tilemap 引用、`TileLightingSystem` 調 **Lighting Bounds**（要蓋住整張地圖） |
| **不用 Tilemap、接自製地圖資料** | 場景放 `ScriptedLightingMapSource`，指給 `TileLightingSystem` 的 **Map Source**，程式用 `SetCell(cell, transmittance, albedo)` 寫入牆與地板；純 C# 資料層可實作 `ITileLightingMapSource` 後用 `SetMapSource` 注入 |
| **手動掛 RenderFeature** | 選 `Assets/Settings/Renderer2D.asset` → Add Renderer Feature → Tile Lighting Render Feature，Shader 欄指定 `TileLightingComposite` |

沒列在 Tile Entries 表裡的 tile 一律視為「全透光地板、albedo 灰」；
空格（沒鋪 tile）透光但不反彈。

## 自發光 / 特效材質怎麼選

`TileLighting/` 系列 shader 用法與 URP 內建同名 shader 完全相同，
多一個 **Immunity** 滑桿（材質 Inspector 底部「Tile Lighting」區塊）：
**0 = 正常被光照壓暗（同 URP 原版）、1 = 完全自發光（黑暗中維持原亮度）、
中間值 = 暗處隱約可見**。

| 物件 | 用這個 shader |
|---|---|
| SpriteRenderer | `TileLighting/Sprite-Unlit` |
| 粒子特效 | `TileLighting/Particles/Unlit` |
| Mesh / Quad / Trail / Line | `TileLighting/Unlit` |
| 發光體 sprite（要 HDR 顏色） | `TileLighting/Sprite-Glow`（Immunity 預設 1，Tint 是 HDR 色） |

**HDR 泛光**：把材質的 HDR 顏色亮度拉 > 1（`Sprite-Glow` 的 **Tint**、
`Particles/Unlit` 的 **_EmissionColor**），配合場景 Global Volume 的 Bloom
（範例 profile：`Samples~/Demo/PostFxProfile.asset`）就會泛光。
注意 `SpriteRenderer.color` 是 LDR，HDR 一定要從材質屬性給。

## Runtime API

- 程式改 tile 後呼叫 `TileLightingSystem.Instance.NotifyMapChanged()`
  （Editor 內用 Tile Palette 畫、或 `ScriptedLightingMapSource.SetCell` 會自動觸發）。
- 程式改光源屬性用 `TileLightSource2D` 的 `Color` / `Intensity` / `Range` property，會自動 dirty。
- `TileLightingSystem.Instance.LastComputeMilliseconds` 可觀察單次全圖重算耗時。

## 效能觀察

`TileLightingSystem` 勾選 **Show Debug Stats**：畫面左上角顯示 FPS、重算頻率與
各階段耗時。**靜止時重算應為 0 次/秒**，光源移動、畫 tile、調參數時才會 > 0。
Editor 風扇大聲通常是不鎖幀，勾 Game view 的 **VSync (Game view only)** 即可。

## 調校建議

- 光源 Range 是「光衰減到閾值的距離（格）」，邊緣有 soft knee，不會有截斷邊。
- 漸層嫌硬：Settings 的 **Texture Subdivisions** 調到 3~4。
- Subdivisions 設 1 是降級模式：天花板完全不受光、漏光只剩粗糙的半格漸層，
  也不做天花板的 3D 位移（不建議）。
- 反彈爆亮不用擔心：能量每輪幾何遞減，shader 端也有 saturate 保底。
