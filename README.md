# Tile Lighting — Tile-Based 光傳播系統

Core Keeper 風格的 2D tile 光照：光在格子間泛洪擴散、逐格衰減、牆吸光遮蔽，
有色地板反彈染色（color bleeding），可選硬邊格子或平滑漸層。
架構、設計決策與已知限制見 [HANDOFF.md](HANDOFF.md)。

## 快速開始

若要使用內附場景，請在 **Window > Package Manager > Tile Lighting > Samples**
匯入 **Demo**；Unity 會將內容複製到專案的 `Assets/Samples/Tile Lighting/0.1.1/Demo`。

1. 2D Renderer asset 加 **Tile Lighting Render Feature**（見下表「手動掛 RenderFeature」）。
2. **Create > Tile Lighting > Settings** 建立設定資產（環境光、反彈與傳播參數）。
3. 場景放 `TilemapLightingMapSource`，指定 Ground / WallTop 兩層 Tilemap，
   需要調地板反光顏色時再到它的 **Tile Entries** 加行。
4. 場景放 `TileLightingSystem`：指定 Settings、**Map Source**（上一步的元件）
   與 **Lighting Center / Lighting Size**（範圍中心與尺寸，cell 座標，要蓋住整張地圖）。
5. 任意 GameObject 掛 `TileLightSource2D` 當光源，按 Play。

光照只看兩層 Tilemap：

- **WallTop** 牆頂：**有 tile 的格子就是實心區**，完全不透光、不反彈。
- **Ground** 地板：非實心區的表面顏色（反彈光的顏色）由這層的 tile 決定。

非實心區一律透光，沒有半透光的中間狀態。牆面（WallFace）層純粹是顯示用，
光照不讀它——牆面的受光是實心區最南那格算出來的，見「牆面直射加亮」。

**牆頂是抬高的表面**：光照平面就是地板平面，grid 貼齊格線。牆頂 sprite 通常靠
`tileAnchor` 畫在抬高的位置（專案是 `y = 1.12`，等於上偏 0.62 格），所以 **WallTop
Tilemap 的材質必須設成 `TileLighting/WallTop`**，並把 Settings 的 **Wall Top Height**
設成同樣的位移量（本專案 0.62），shader 才知道要把畫面位置對回牆頂實際站的那一格。

牆頂的亮度走**獨立的一張光照貼圖**：每個牆頂格取「周圍 8 格地板」的平均，
再依 **Wall Top Inward Flow** 一圈一圈往牆內衰減。解析度與漸層都跟地板分開設，
所以牆頂與地板的漸層不會混在一起，交界就是牆頂 sprite 的邊緣。

## 想做什麼，去哪裡改

| 想做的事 | 操作 |
|---|---|
| **加新光源** | 任意 GameObject 加 `TileLightSource2D` 元件，調 Color / Intensity / Range（單位：格）。Play 中拖動時光場平滑跟隨 |
| **讓某格擋光** | 在 **WallTop** 層畫上 tile（畫哪個 tile 都一樣，光照只看有沒有） |
| **調地板反光顏色** | `TilemapLightingMapSource` 的 **Tile Entries** 加一行，指定該地板 tile 與 **Albedo**（反彈光 = 入射光 × Albedo） |
| **環境暗度 / 夜色** | Settings 的 **Ambient Color**（黑 = 全黑洞穴、深藍 = 夜晚） |
| **反彈光** | Settings 的 **Bounce Count**（0 = 關）、**Bounce Strength**（強度）、**Bounce Falloff**（擴散距離） |
| **光照解析度** | Settings 的 **Texture Subdivisions**（每 tile 細分數 1~4，預設 2）：越高格子越細、光源移動越平滑，成本 ×n² |
| **亮暗漸層 / 硬邊格子** | Settings 的 **Smooth Gradient**（預設關）：關 = 每個子格一塊實色、看得到光照網格；開 = Hermite 內插平滑過渡 |
| **光斑形狀（圓 / 八角星）** | Settings 的 **Circular Falloff**（預設開）：開 = 正圓；關 = 看得到 8 方向泛洪造成的八角星光芒 |
| **打散光斑輪廓** | Settings 的 **Light Shape Noise**（格，預設 0 = 關）與 **Light Shape Noise Scale**（幾格一個起伏）：讓光的輪廓不規則、看不出特定圖形。噪點錨在世界格線上，燈移動時形狀會跟著地形變。圓 / 八角星兩種模式都能加 |
| **牆面直射加亮** | Settings 的 **Wall Direct Boost**（0~2，預設 0.8）：被直接照射的牆面加亮。0 = 關閉 |
| **牆頂受光** | Settings 的 **Lit Wall Top**（預設關）：關 = 所有牆頂全黑；開 = 牆頂依周圍地板受光。牆頂 Tilemap 的材質要用 `TileLighting/WallTop` 才有作用 |
| **牆頂高度** | Settings 的 **Wall Top Height**（格，預設 0.62）：牆頂 sprite 在畫面上往上偏移的量，用來對回它實際站的那一格。填 WallTop Tilemap `tileAnchor.y − 0.5` 的值。數值本身不影響亮暗 |
| **牆頂解析度 / 漸層** | Settings 的 **Wall Top Subdivisions**（1~4，預設 1）與 **Wall Top Smooth Gradient**，與地板的同名設定各自獨立 |
| **牆頂內部亮度** | Settings 的 **Wall Top Inward Flow**（0~1，預設 0.5）：外圈亮度往牆內流進去的比例，每往內一圈乘一次。0 = 只有外圈亮、牆內全黑 |
| **換地圖 / 擴大範圍** | `TilemapLightingMapSource` 上換 Tilemap 引用、`TileLightingSystem` 調 **Lighting Center / Lighting Size**（要蓋住整張地圖） |
| **不用 Tilemap、接自製地圖資料** | 場景放 `ScriptedLightingMapSource`，指給 `TileLightingSystem` 的 **Map Source**，程式用 `SetCell(cell, solid, albedo)` 寫入實心區與地板；純 C# 資料層可實作 `ITileLightingMapSource` 後用 `SetMapSource` 注入 |
| **手動掛 RenderFeature** | 選 `Assets/Settings/Renderer2D.asset` → Add Renderer Feature → Tile Lighting Render Feature，Shader 欄指定 `TileLightingComposite` |

Tile Entries 只管地板的表面顏色：沒列在表裡的地板 tile 一律視為白色；
Ground 層是空格（沒鋪 tile）則不反彈。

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
| 牆頂 Tilemap | `TileLighting/WallTop`（沒有 Immunity，改吃牆頂專用光照貼圖） |

**HDR 泛光**：把材質的 HDR 顏色亮度拉 > 1（`Sprite-Glow` 的 **Tint**、
`Particles/Unlit` 的 **_EmissionColor**），再自行在場景放 Global Volume 掛 Bloom
（threshold 1 = 只有 HDR > 1 的顏色泛光，壓暗後的一般畫面不受影響），
相機也要開 **Post Processing**。注意 `SpriteRenderer.color` 是 LDR，
HDR 一定要從材質屬性給。Demo 場景沒有附 Volume。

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
- 漸層嫌硬：先開 **Smooth Gradient**（預設關，關的時候每個子格是一塊實色），
  還不夠再把 **Texture Subdivisions** 調到 3~4。
- Subdivisions 設 1 是降級模式：格內沒有子格可表現漸層，牆面立面也不做直向補滿（不建議）。
- 反彈爆亮不用擔心：能量每輪幾何遞減，shader 端也有 saturate 保底。
