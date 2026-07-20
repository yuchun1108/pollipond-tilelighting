# Tile Lighting — 交接文件（架構、設計決策、限制）

使用者操作說明在 [README.md](README.md)；本文件記錄架構、設計決策的來龍去脈、
已知限制與未來路線，供接手開發或日後回顧用。

## 系統概觀

Core Keeper 風格的 2D tile 光照：光從光源在格子間 BFS 泛洪擴散、逐格指數衰減、
牆吸光遮蔽，被照亮的有色地板把光染色再反彈（color bleeding）。

渲染流程：`LightPropagator` 算出每子格 linear RGB → 寫入 `RGBAHalf` 光照貼圖
（1 tile = Subdivisions² 個 pixel）→ `TileLightingRenderFeature` 在
`AfterRenderingTransparents` 畫全螢幕三角形，用 `Blend DstColor Zero` 把畫面乘上
`clamp(ambient + 該位置光照, TILE_LIGHT_MIN_FACTOR, 1)`（Hermite 平滑取樣）。

## 架構

| 檔案 | 職責 |
|---|---|
| `TileLightingSystem.cs` | 場景單例。管光源註冊、快取、光照貼圖，dirty 時在 LateUpdate 重算；`SetMapSource` 可注入純 C# 地圖來源 |
| `TileLightSource2D.cs` | 光源元件（Color / Intensity / Range），移動超過 epsilon 自動 MarkDirty |
| `TileLightingSettings.cs` | ScriptableObject：環境光、反彈、解析度與傳播參數（無 Tilemap 相依） |
| `ITileLightingMapSource.cs` | 地圖資料來源 interface：座標轉換 + 每格光學屬性 + MapChanged event，核心與 Tilemap 解耦的接縫 |
| `TileLightingMapSource.cs` | interface 的 MonoBehaviour 基底，供場景元件型來源繼承 |
| `TilemapLightingMapSource.cs` | Tilemap 實作：三層查表（Ceiling > Wall > Ground）＋ tile 光學屬性表，tile 變更自動通知；唯一依賴 UnityEngine.Tilemaps 的執行期程式 |
| `ScriptedLightingMapSource.cs` | 純程式實作：`SetCell` 寫入每格透光率 / albedo，接自製地圖資料用 |
| `LightingGrid.cs` | 從 MapSource 建每子格透光率 / albedo / 牆面法線快取 |
| `LightPropagator.cs` | 純 C# 演算法：BFS 泛洪 + N 輪反彈，不碰場景物件 |
| `Rendering/TileLightingRenderFeature.cs` | RenderGraph 全螢幕 pass，注入 2D Renderer |
| `Rendering/TileLightingComposite.shader` | 乘法壓暗（Blend DstColor Zero）+ 平滑取樣 |
| `Rendering/TileLightingCommon.hlsl` | 共用取樣函式與 `TILE_LIGHT_MIN_FACTOR`，composite 與所有補償 shader 必須同一套 |
| `Rendering/TileLightingSpriteGlow.shader` | 發光體 sprite：預除補償 + HDR Tint + Immunity（預設 1） |
| `Rendering/TileLightingSpriteUnlit.shader` | URP `2D/Sprite-Unlit-Default` 複製版 + Immunity（預設 0） |
| `Rendering/TileLightingParticlesUnlit.shader`（+ ForwardPass / Input hlsl） | URP `Particles/Unlit` 複製版 + Immunity |
| `Rendering/TileLightingUnlit.shader`（+ ForwardPass / Input hlsl） | URP `Unlit` 複製版 + Immunity |
| `Editor/TileLightingClonedShaderGUI.cs` | 反射包裝 URP internal shader GUI，追加 Immunity 欄位 |
| `Samples~/Demo/EmissiveDemoMover.cs` | Demo 用：兩點間往返移動，對照補償效果 |

## 資料慣例

- cell 座標空間：cell (i, j) 的中心是 (i + 0.5, j + 0.5)；`WorldToCellContinuous`
  不支援 Tilemap cell gap。
- 空格（沒鋪 tile / 沒 SetCell）：透光率 1、albedo 黑（光可通過但不反彈）。
- Tilemap 來源中沒登記在 Tile Entries（`TilemapLightingMapSource` 上）的 tile：全透光、albedo 灰。
- 地板 / 牆判斷統一走 `LightPropagator.IsFloor`（透光率 ≥ 0.5 為地板，恰等於閾值歸地板）。
- 地圖結構慣例：牆正面（Wall 層）的上面一定要有天花板（Ceiling 層）。
  牆面「直向補滿」依賴此慣例——手動畫「面朝南 1 格厚牆、北側直接是地板」會漏光。
- 天花板投影慣例（Subdivisions ≥ 2）：天花板是高度 1 的牆頂，斜投影下繪製位置比
  實體方塊（footprint）北移一格。遮光放在「北鄰有天花板」的格子，天花板螢幕格
  顯示的光照複製 footprint 的值（見決策 8）。

## 設計決策紀錄

### 1. 與 Tilemap 解耦（MapSource 抽象）

核心演算法（`LightPropagator`）本來就是純資料運算；Tilemap 依賴只存在於
「重建光學屬性快取」與「世界↔cell 座標轉換」兩處，抽成 `ITileLightingMapSource`
interface 後徹底解耦。`LightingGrid.Rebuild` 只吃 interface；`TileLightingSystem`
的座標轉換轉發給 MapSource。tile 光學屬性表放在 `TilemapLightingMapSource` 上
（不在核心 Settings），所以核心程式碼與 Settings 資產完全不碰 UnityEngine.Tilemaps。

接自製地圖資料的三條路：場景元件用 `ScriptedLightingMapSource`（Dictionary 存格子，
`SetCell` 自動 notify）；要自訂就繼承 `TileLightingMapSource`；
純 C# 資料層（不依賴 MonoBehaviour）直接實作 `ITileLightingMapSource`，
用 `TileLightingSystem.SetMapSource` 注入。

地圖變更通知走 MapSource 的 `MapChanged` event（系統在 OnEnable 訂閱），
MapSource 不反向依賴系統 singleton；Tilemap 的 tile 變更監聽
（`Tilemap.tilemapTileChanged`）在 `TilemapLightingMapSource` 內。

### 2. 自發光補償：預除法（而非排序法）

全螢幕壓暗會影響所有物件，「自發光不變暗」有兩條路：

- **預除補償（採用）**：物件 shader 先把顏色 `÷ factor`，稍後全螢幕 `× factor`
  精確抵銷。對 Alpha / Additive / Premultiply / Modulate 混合在數學上都精確
  （背景照常變暗、自身貢獻不變），且不動渲染順序、sorting / 遮擋正常。
  代價：相機必須開 HDR（預除後顏色 > 1，LDR buffer 會 clamp 導致暗處變暗；
  `UniversalRP.asset` 已開）。
- **排序法（未採用）**：composite 之後再畫一個 Layer。任何內建材質都可用，
  但物件永遠疊最上層、不會被牆遮擋，只適合全螢幕級特效。

補償強度做成材質參數 **Immunity**：0 = 正常受壓暗、1 = 完全自發光、
中間值 = 暗處隱約可見（「黑暗中的眼睛」型效果的基礎；可再配
`1 - Luminance(factor)` 控制 alpha 做「越暗越浮現」，尚未實作）。

### 3. TILE_LIGHT_MIN_FACTOR：壓暗乘數下限

踩過的坑：Demo Settings 的 Ambient 是純黑，黑暗處 factor = 0，「畫面 × 0」之後
資訊全失、任何除法補償都救不回（除法端的防除零 clamp 擋不住後面被乘 0）。
解法是把下限做進系統：composite 輸出的乘數 clamp 在
`TILE_LIGHT_MIN_FACTOR`（0.001，sRGB 顯示約 3/255、肉眼等同全黑）以上，
且補償端用**同一個下限**（定義在 `TileLightingCommon.hlsl`，兩邊共用強制一致），
除法與乘法才能精確抵銷。因此 Ambient 純黑也能顯示自發光。

另有全域旗標 `_TileLightActive`（`TileLightingSystem.UploadShaderGlobals` 設 1、
`OnDisable` 設 0）：系統沒運作時補償 shader 自動不除，避免除以過期的光照值；
`IsActive` 同時檢查 `isActiveAndEnabled`，disable 系統時 RenderFeature 停止注入壓暗 pass。

### 4. URP 內建 shader 複製版

內建 URP shader 不知道壓暗 pass 的存在（Emission 再亮也被乘暗），無法「插進」補償，
所以複製常用的三個、只注入補償，其餘原樣：

- 複製：`2D/Sprite-Unlit-Default`、`Particles/Unlit`、`Unlit`。
  沒複製：`Lit` / `SimpleLit` / `Particles/Lit`（3D 受光材質，被壓暗才正確）、
  `Sprite-Lit-Default`（吃 URP 2D 燈光，與壓暗語意衝突，補償會變雙重光照）。
- **SRP batcher 限制**：材質屬性必須進 `UnityPerMaterial` CBUFFER 且所有 pass
  排版一致，所以 `_Immunity` 要加就得連 Input hlsl 一起複製
  （`TileLightingUnlitInput.hlsl` / `TileLightingParticlesUnlitInput.hlsl`），
  各 shader 的**所有 pass** 都改用本地 Input。Sprite-Unlit 的 CBUFFER 在 shader 內，直接加。
- **材質 Inspector**：URP 的 `UnlitShader` / `ParticlesUnlitShader` GUI 類是
  `internal` 不能繼承，`TileLightingClonedShaderGUI` 用反射
  （以 public 的 `UnityEditor.BaseShaderGUI` 定位 assembly）建立原版 GUI 實例並轉發
  `OnGUI` / `ValidateMaterial` / `AssignNewShaderToMaterial`，末尾追加
  「Tile Lighting」區塊畫 Immunity。找不到型別（URP 升版）時警告並退回預設 Inspector。
- 世界座標來源：粒子版用 Varyings 現成的 `positionWS`；Sprite-Unlit 版在 Varyings
  加 `worldPosXY : TEXCOORD8`；mesh Unlit 版 Varyings 沒有世界座標，改由螢幕座標
  反推（`ComputeWorldSpacePosition`，沿用相機正交不旋轉的假設）。
- `TileLighting/Unlit` 已裁掉 2D 用不到的 GBuffer / Meta / MotionVectors / XR pass。
- **版本凍結風險**：複製版凍結在目前 URP 版本
  （`com.unity.render-pipelines.universal@cdf909593d80`，Unity 6.4 / 6000.4.10f1）。
  升級 URP 後若內建 shader 有大改，需從 PackageCache 重新同步並重注入補償段
  （搜尋「TileLighting 預除補償」註解即可找到注入點）。

### 5. Sprite-Glow 與複製版的分工

`Sprite-Glow`（原名 EmissiveSprite，已改名）是唯一有 **[HDR] Tint** 的 sprite shader
——`SpriteRenderer.color` 內部是 LDR（Color32），HDR 顏色只能從材質屬性給。
Immunity 預設 1（發光體專用）；複製版預設 0（= URP 原版行為）。
兩個 Demo 材質（`EmissiveGlow.mat` / `EmissiveGlowHDR.mat`）都用它。
改名時保留了 .meta GUID，材質引用未斷。

### 6. Bloom / HDR 設定

- Bloom 走 URP 後製：相機開 `renderPostProcessing`、場景放 `Global Volume` 掛
  Bloom profile（範例 `Samples~/Demo/PostFxProfile.asset`：threshold 1 / intensity 0.8 /
  scatter 0.7）。threshold 1 = 只有 HDR > 1 的顏色泛光；一般畫面壓暗後 ≤ 1 不受影響。
- 後製在 composite 之後執行，所以補償物件的 HDR 值（如 Tint 亮度 4）穿過壓暗後
  仍是 4，Bloom 光暈在亮暗區都穩定。
- 歷史：`Assets/Scenes/SampleScene/Global Volume Profile.asset` 是更早嘗試留下的
  孤兒 profile（場景中無 Volume 引用、Bloom intensity 0），可刪。

### 8. 天花板 3D 投影：遮光下移一格 + 顯示北移一格

天花板 tile 畫在螢幕 (x, y) 時，它代表的實體方塊 footprint 其實在 (x, y−1)
（高度 1 的牆頂，斜投影往北位移一格）。若直接把天花板螢幕格當遮光格會有兩個問題：
最北列天花板與北側房間最南列地板重疊的格子被誤判為牆（光源放在那裡整個失效）、
以及天花板上的漏光位置比 3D 正確位置南偏一格。

Subdivisions ≥ 2 時的做法（`LightingGrid.Rebuild` + `LightPropagator.ProjectCeilingDisplay`）：

- **遮光下移**：地面光照平面的遮光判定改為「北鄰一格有天花板 → 本格用該天花板的
  光學屬性（= footprint 遮光）」，否則查天花板層以外（Wall > Ground）。
  重疊格因此是可通行地板，光源在那裡正常發光、反彈。
- **顯示北移**：光照（含反彈）算完後，天花板螢幕格的貼圖值改複製 footprint
  （南邊一格）的原始值——由北往南迭代，footprint 自己也是天花板時才不會先被覆寫。
  南房間打亮牆面時天花板南緣出現漏光、北房間的光在天花板北緣漏光，位置都比
  地面圖樣北移一格。
- **牆面格北 rim 清除**：1 格厚牆的 footprint 螢幕格是牆面（非天花板）不會被覆寫，
  北面 rim 已搬到上方天花板顯示，需清掉牆面 tile 頂端子格列避免背光亮線；
  隨後 `FillWallFaces` 會用南面值補滿（順序：ProjectCeilingDisplay → FillWallFaces）。

Subdivisions = 1 是降級模式：格內沒有子格可表現漸層，維持舊的螢幕空間遮光
（天花板自身遮光），顯示端把天花板格歸零（不受光）；漏光靠貼圖平滑取樣在
天花板格內形成半格漸層，不會再把光帶過天花板另一側。代價是重疊格的光源
在細分 1 下仍不正確（僅顯示端勉強可用），預設細分 2 不受影響。

MapSource 介面為此加了 `TryGetCeilingOptics`（天花板層查詢）與
`GetCellOpticsWithoutCeiling`（Wall > Ground），皆有預設實作
（無天花板概念的來源行為不變）；`ScriptedLightingMapSource` 尚未支援天花板概念，
需要時要加對應的 ceiling 寫入 API。

### 9. 曾評估未走的大方向：整合 URP 2D 光照

若希望材質工作流全面回歸內建（角色受光、法線貼圖、Sprite-Lit/Unlit 原生行為），
正解是放棄全螢幕乘法，把光照貼圖變成一盞 **Sprite 型 Light2D** 鋪滿範圍、
Global Light 2D 降為 ambient：Sprite-Lit 自動受光、Sprite-Unlit / 粒子天生不受光
= 黑暗中發光，所有補償 shader 都可刪。光照計算核心不用動，重寫的是渲染整合層；
需驗證 Light2D blend style 與貼圖更新流程。目前規模用預除補償已足夠，先不做。

## 已知限制

- 相機需**正交且不旋轉**（世界座標換算走 inverse VP / 螢幕反推）。
- 每次變動全圖重算（無局部重算、無 Burst），地圖規模建議 ≤ 256×256。
- 使用 Sprite-Lit 材質的物件仍需場景裡有一盞 Global Light 2D。
- 複製版 shader 凍結於目前 URP 版本（見決策 4）。

## 效能

- Profiler 搜尋 `TileLighting.` 有 RebuildGrid / Propagate / UploadTexture 三個 marker；
  `TileLightingSystem` 勾 **Show Debug Stats** 看畫面左上角統計。
  靜止時重算應為 0 次/秒；若持續重算代表有東西每幀 MarkDirty。
- 實測參考（.NET JIT，Editor Mono 約再乘 3~8 倍）：64×44 + 3 燈 + 1 反彈 ≈ 0.3ms、
  256×256 + 20 燈 + 1 反彈 ≈ 2.2ms，僅變動幀支付。
- Editor 風扇大聲通常是不鎖幀，勾 Game view 的 **VSync (Game view only)**，與本系統無關。

## 未來優化路線（量測到瓶頸再上）

- 大地圖畫牆卡頓：`LightingGrid.Rebuild` 改 `GetTilesBlockNonAlloc` 批次撈取
  （現在走 MapSource 抽象，批次介面要一併設計，例如加 `FillOptics(bounds, ...)` 預設實作）。
- ~~光源 bbox 局部清除 / 掃描~~ 已實作：直接光的清除與 AddDirectLight 掃描限制在
  光源 reach 的 bbox 內，成本與光照範圍成正比、與地圖大小無關（反彈仍是全圖）。
- 燈多、地圖大（256×256 以上）再往下壓：直接光改 scalar 強度泛洪（已驗證 1.5~7 倍）。
- 更大規模：`LightPropagator` 上 Burst + Jobs，搬離主執行緒。
- 遮蔽只能是網格（子格精度最細 1/4 tile）；要真正的多邊形硬影得換 raycast /
  shadow geometry 演算法，會失去泛洪的柔和繞牆與 color bleeding 特性，不建議混用。

## Demo 物件（SampleScene）

- `EmissiveDemo_Mover`：兩點間往返穿過亮暗區。上 = `Glow_Emissive`（補償）、
  中 = `Glow_HDR`（HDR Tint 4 + Bloom）、下 = `Glow_Normal`（無補償，會隨環境明滅）。
- `EmissiveDemo_Static`：黑暗角落。左 = 補償、右 = 無補償、上 = HDR。
- 讀取某位置亮度做遊戲邏輯（潛行判定等）：光照結果在 `TileLightingSystem._lightBuffer`
  （private），尚無公開取樣 API；需要時加 `SampleLight(Vector3 worldPos)` 做 bilinear
  取樣 + ambient 即與畫面一致（曾討論、未實作）。
