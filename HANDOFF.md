# Tile Lighting — 交接文件（架構、設計決策、限制）

使用者操作說明在 [README.md](README.md)；本文件記錄架構、設計決策的來龍去脈、
已知限制與未來路線，供接手開發或日後回顧用。

## 系統概觀

Core Keeper 風格的 2D tile 光照：光從光源在格子間 BFS 泛洪擴散、逐格指數衰減、
牆吸光遮蔽，被照亮的有色地板把光染色再反彈（color bleeding）。

渲染流程：`LightPropagator` 算出每子格 linear RGB → 寫入 `RGBAHalf` 光照貼圖
（1 tile = Subdivisions² 個 pixel）→ `TileLightingRenderFeature` 在
`AfterRenderingTransparents` 畫全螢幕三角形，用 `Blend DstColor Zero` 把畫面乘上
`clamp(ambient + 該位置光照, TILE_LIGHT_MIN_FACTOR, 1)`（可選 Hermite 平滑取樣，見決策 12）。

## 架構

| 檔案 | 職責 |
|---|---|
| `TileLightingSystem.cs` | 場景單例。管光源註冊、快取、光照貼圖，dirty 時在 LateUpdate 重算；`SetMapSource` 可注入純 C# 地圖來源 |
| `TileLightSource2D.cs` | 光源元件（Color / Intensity / Range），移動超過 epsilon 自動 MarkDirty |
| `TileLightingSettings.cs` | ScriptableObject：環境光、反彈、解析度、光形狀、牆頂與傳播參數（無 Tilemap 相依） |
| `ITileLightingMapSource.cs` | 地圖資料來源 interface：座標轉換 + 每格光學屬性 + MapChanged event，核心與 Tilemap 解耦的接縫 |
| `TileLightingMapSource.cs` | interface 的 MonoBehaviour 基底，供場景元件型來源繼承 |
| `TilemapLightingMapSource.cs` | Tilemap 實作：WallTop 層有 tile = 實心區，Ground 層查 albedo 表，tile 變更自動通知；唯一依賴 UnityEngine.Tilemaps 的執行期程式 |
| `ScriptedLightingMapSource.cs` | 純程式實作：`SetCell` 寫入每格是否實心 / albedo，接自製地圖資料用 |
| `LightingGrid.cs` | 從 MapSource 建每子格 solid / albedo / 牆面法線快取 |
| `LightPropagator.cs` | 純 C# 演算法：BFS 泛洪 + N 輪反彈，不碰場景物件 |
| `WallTopLightBuilder.cs` | 純 C# 演算法：由地板光算出牆頂專用光照（相鄰地板平均 + 逐圈往內衰減） |
| `Rendering/TileLightingRenderFeature.cs` | RenderGraph 全螢幕 pass，注入 2D Renderer |
| `Rendering/TileLightingComposite.shader` | 乘法壓暗（Blend DstColor Zero）+ 平滑取樣 |
| `Rendering/TileLightingCommon.hlsl` | 共用取樣函式與 `TILE_LIGHT_MIN_FACTOR`，composite 與所有補償 shader 必須同一套 |
| `Rendering/TileLightingSpriteGlow.shader` | 發光體 sprite：預除補償 + HDR Tint + Immunity（預設 1） |
| `Rendering/TileLightingWallTop.shader` | 牆頂 Tilemap 專用：改讀牆頂專用光照貼圖，畫面位置往下位移對回 footprint（決策 10、13） |
| `Rendering/TileLightingSpriteUnlit.shader` | URP `2D/Sprite-Unlit-Default` 複製版 + Immunity（預設 0） |
| `Rendering/TileLightingParticlesUnlit.shader`（+ ForwardPass / Input hlsl） | URP `Particles/Unlit` 複製版 + Immunity |
| `Rendering/TileLightingUnlit.shader`（+ ForwardPass / Input hlsl） | URP `Unlit` 複製版 + Immunity |
| `Editor/TileLightingClonedShaderGUI.cs` | 反射包裝 URP internal shader GUI，追加 Immunity 欄位 |

## 資料慣例

- cell 座標空間：cell (i, j) 的中心是 (i + 0.5, j + 0.5)；`WorldToCellContinuous`
  不支援 Tilemap cell gap。
- **實心區判斷**：WallTop 層有 tile = 實心（完全不透光、不反彈），沒有 = 透光。
  沒有半透光的中間狀態，格子只有 solid / 非 solid 兩種（見決策 8）。
- 空格（Ground 沒鋪 tile / 沒 SetCell）：透光、albedo 黑（光可通過但不反彈）。
- 沒登記在 Tile Entries（`TilemapLightingMapSource` 上）的地板 tile：albedo 白。
- 牆面（WallFace 層）光照不讀，純顯示用。**只畫南面**，所以實心格只收從南邊進來的
  光（見決策 15）。南面表面子格受光後由 `FillWallFaces` 往上補滿一格 tile 的高度。
- **光照平面 = 地板平面**：grid 貼齊格線、不做任何位移。牆頂被畫在抬高的位置，
  這件事由 `TileLighting/WallTop` shader 在取樣時處理（見決策 10）。

## 設計決策紀錄

### 1. 與 Tilemap 解耦（MapSource 抽象）

核心演算法（`LightPropagator`）本來就是純資料運算；Tilemap 依賴只存在於
「重建光學屬性快取」與「世界↔cell 座標轉換」兩處，抽成 `ITileLightingMapSource`
interface 後徹底解耦。`LightingGrid.Rebuild` 只吃 interface；`TileLightingSystem`
的座標轉換轉發給 MapSource。tile albedo 表放在 `TilemapLightingMapSource` 上
（不在核心 Settings），所以核心程式碼與 Settings 資產完全不碰 UnityEngine.Tilemaps。

接自製地圖資料的三條路：場景元件用 `ScriptedLightingMapSource`（Dictionary 存格子，
`SetCell` 自動 notify）；要自訂就繼承 `TileLightingMapSource`；
純 C# 資料層（不依賴 MonoBehaviour）直接實作 `ITileLightingMapSource`，
用 `TileLightingSystem.SetMapSource` 注入。

地圖變更通知走 MapSource 的 `MapChanged` event（系統在 OnEnable 訂閱），
MapSource 不反向依賴系統 singleton；Tilemap 的 tile 變更監聽
（`Tilemap.tilemapTileChanged`）在 `TilemapLightingMapSource` 內。

MapSource 另外要回報 `IsValid`：場景卸載時 MapSource 依賴的物件（`TilemapLightingMapSource`
的 `layoutGrid`）可能比 MapSource 元件本身先被銷毀，而系統的 `LateUpdate` 還會再跑一次。
系統在 `LateUpdate` 開頭問 `IsValid`，一次擋掉全部座標轉換與屬性查詢，不必逐個方法加判斷。
基底 `TileLightingMapSource` 的預設實作只檢查元件自己還在不在，子類若另有依賴要覆寫。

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
Demo 材質 `EmissiveGlow.mat` 用它。
改名時保留了 .meta GUID，材質引用未斷。

### 6. Bloom / HDR 設定

- Bloom 走 URP 後製：相機開 `renderPostProcessing`、場景放 `Global Volume` 掛
  Bloom（建議 threshold 1 / intensity 0.8 / scatter 0.7）。threshold 1 = 只有 HDR > 1
  的顏色泛光；一般畫面壓暗後 ≤ 1 不受影響。**Demo 場景沒有附 Volume**，要驗 Bloom 得自己放。
- 後製在 composite 之後執行，所以補償物件的 HDR 值（如 Tint 亮度 4）穿過壓暗後
  仍是 4，Bloom 光暈在亮暗區都穩定。

### 8. 實心區二元化：WallTop 決定遮光，拿掉透光率

原本每格帶一個 0~1 的透光率、以 0.5 為門檻分地板 / 牆，並額外處理「天花板是
高度 1 的牆頂、斜投影下繪製位置比實體方塊北移一格」——遮光下移一格、顯示北移一格。
這套投影假設「牆頂畫在 footprint 北邊一格」，與本專案的畫法（WallTop 畫在牆格
本身、只用 `tileAnchor.y` 做次格視覺位移）不合，所以整段位移邏輯連同透光率一起移除：

- **實心區 = WallTop 層有 tile**，直接對應，不做任何格位位移。實心必定不透光、
  不反彈；非實心必定透光。中間值（玻璃、柵欄）目前不支援。
- `LightingGrid.Transmittance`（`float[]`）換成 `Solid`（`bool[]`），
  `LightPropagator.IsFloor` / `FloorTransmittance` 一併刪除，所有判斷改讀 `Solid`。
  泛洪的衰減不再乘出發格透光率，改成「實心格只進不出」（光源自己那格例外），
  數學上等同原本透光率只有 0 / 1 的情形。
- `ProjectCeilingDisplay`（顯示北移 + 牆面格北 rim 清除）整個刪除；
  `FillWallFaces` 保留且不再依賴前者，只補滿實心區最南那格（南鄰非實心的 tile）。
- MapSource 介面的 `TryGetCeilingOptics` / `GetCellOpticsWithoutCeiling` 刪除，
  當時收斂成單一 `GetCellOptics`（後來拆成 `IsSolid` / `GetAlbedo`）。
- `TilemapLightingMapSource` 從三層 Tilemap 減為兩層（Ground / WallTop）；
  WallFace 層純顯示、光照不讀。Tile Entries 只剩 Tile + Albedo（預設白）。

若之後真要半透光材質，回到 `float[]` 是可行的，但要一併想清楚它與「牆面法線 /
斜角漏光 / 反彈種子」這幾個二元判斷的關係——原本 0.5 門檻造成的「0.6 是暗地板、
0.4 是漏光牆」不直覺，是這次拿掉的主因之一。

### 9. 曾評估未走的大方向：整合 URP 2D 光照

若希望材質工作流全面回歸內建（角色受光、法線貼圖、Sprite-Lit/Unlit 原生行為），
正解是放棄全螢幕乘法，把光照貼圖變成一盞 **Sprite 型 Light2D** 鋪滿範圍、
Global Light 2D 降為 ambient：Sprite-Lit 自動受光、Sprite-Unlit / 粒子天生不受光
= 黑暗中發光，所有補償 shader 都可刪。光照計算核心不用動，重寫的是渲染整合層；
需驗證 Light2D blend style 與貼圖更新流程。目前規模用預除補償已足夠，先不做。

### 10. 牆頂高度：取樣端位移，不烘進 grid

牆頂 sprite 用 `tileAnchor` 往上偏移繪製（專案是 `y = 1.12`，相對預設 0.5 = 上偏
0.62 格），光照貼圖卻貼齊格線。

**走過的彎路**：先在建 grid 時逐子格反向套用位移（`SolidDisplayOffset` + `FillSolid`），
把實心區整塊搬上去。能對齊，但位移量被量化成 1 / Subdivisions 格——0.62 在細分 2
只能落在 0.5、細分 4 落在 0.75，且細分上限是 4，任意位移量都對不準。
成本也差：`IsSolid` 查詢從 tile 數變成子格數。

**現在的做法**：grid 回到地板平面（實心區 = WallTop 的格子，物理上正確的 footprint，
不搬移），牆頂改用專屬 shader `TileLighting/WallTop`，在 fragment 取樣時用
`worldPos − (0, WallTopHeight × cellSize.y)` 把畫面位置對回 footprint——位移是連續的，
**位移量給多少都精確**。（讀的是哪張貼圖見決策 13。）

抵銷全螢幕壓暗的手法就是決策 2 的預除補償推廣版：

```
牆頂顏色 × SampleTileLightWallTopFactor(p) / SampleTileLightFactor(p)
```

除掉稍後全螢幕會乘上的 `factor(p)`、換成 footprint 的 factor，數學上精確。
`_TileLightActive = 0`（系統停用）時 lerp 回 1，完全不動顏色。

代價：牆頂 Tilemap 必須用專屬材質（專案是 `Assets/Content/Stage/WallTopLit.mat`），
不能用內建 Sprite-Unlit-Default——這與其他 `TileLighting/` 複製版是同一個限制。
另外**遮蔽形狀仍然是格子級的**：光場本身就是貼齊格線的貼圖，牆的陰影邊界只能落在
子格邊界上，這條沒有辦法靠取樣位移解決（要非量化的陰影邊界得換幾何式演算法，
會失去泛洪的柔和繞牆與 color bleeding，見「未來優化路線」）。

### 11. 牆頂受光開關

`TileLightingSettings.LitWallTop`（預設**關**）與 `WallTopHeight`（預設 0.62 格）
都只影響渲染，不進傳播演算法——`TileLightingSystem.UploadShaderGlobals` 把它們打包成
全域 `_TileLightWallTop`（x = 世界座標 Y 位移、y = 是否受光、z = 是否平滑），由決策 10 的
`SampleTileLightWallTopFactor` 消費：

- 關閉時牆頂只吃環境光（`clamp(ambient, MIN, 1)`），一律全黑、光照不到；
  `WallTopLightBuilder` 與牆頂貼圖上傳也整個跳過，不付成本。
- 開啟時讀決策 13 的牆頂專用貼圖。
- `WallTopHeight` 是**純對位參數**：填 WallTop Tilemap 的 `tileAnchor.y − 0.5`。
  填錯會對到隔壁格（亮度張冠李戴），但數值大小本身不再影響亮暗
  （舊版是「往南取樣多遠」，會當亮度旋鈕用，已不是了）。

### 12. 亮暗漸層開關

`TileLightingSettings.SmoothGradient`（預設**關**）：關閉時光照貼圖用
`FilterMode.Point`、shader 直接取樣，每個子格是一塊實色、看得到光照網格；
開啟時回到 bilinear + `TileLightingCommon.hlsl` 的 UV smoothstep 重整（Hermite）。
shader 端靠全域 `_TileLightSmooth` 分支，composite 與所有補償 shader 共用同一函式，
預除補償照樣精確抵銷。

### 13. 牆頂光照獨立成第二張貼圖

原本牆頂就是拿地板的光照貼圖往南偏移取樣，所以牆頂的解析度、漸層、亮度分布
全部綁在地板上，牆頂看起來只是地板光場的延伸；而且會被 bilinear 從外側暈進來，
沒有明確的牆頂／地板分界。改成獨立算一張 `_TileLightWallTopTex`：

- `WallTopLightBuilder.Build` 在 `Recompute` 的傳播之後跑，輸出解析度用
  `WallTopSubdivisions`（與地板的 `TextureSubdivisions` 各自獨立）。
- 第 0 圈：實心格取**周圍 8 格（含對角）非實心格**的地板光平均。含對角是刻意的，
  否則凹角會出現突兀的暗塊。兩邊解析度不同時的對位在 `AverageFloorLight` 處理
  （牆頂格覆蓋到的地板子格全部平均）。
- 第 k 圈：往牆內擴散，值 = 已指派鄰居的平均 × `WallTopInwardFlow`，逐圈複利衰減。
  `0` = 只有外圈亮、牆內全黑；`1` = 完全流入。同一圈的格子先全部算完才一起標記，
  不會互相取用。
- 只讀**非實心**鄰居，所以牆面直射加亮（決策 8 的 `FillWallFaces`）不會漏進牆頂。
- **cutoff**：值掉到 `CutoffThreshold` 以下的格子照樣寫入，但不再當下一圈的擴散起點。
  沒有這條的話每次重算都會掃完整片相連的實心區（地圖大多是岩層時 = 幾乎全圖）。
  第 0 圈也套用，順帶解掉「面向暗房間的那一側把 0 平均進牆內、讓薄牆比厚岩層更暗」。

**擴散深度會洩漏岩層厚度**：光往內擴散幾格是看得出來的，所以一格厚的牆一眼就知道
後面是空的。這件事在演算法層無解（沒有牆頂 sprite 的地方畫不出漸層），要嘛把擴散深度
壓在一格內，要嘛由遊戲端把未探索的空腔也畫成牆頂——本專案走後者，見
`Assets/Scripts/Game/Stage/HANDOFF.md` 的「未挖通的空腔畫成假岩層」。
- shader 端 `SampleTileLightMap` 是從舊 `SampleTileLightFactor` 抽出來的共用取樣，
  地板與牆頂各帶自己的 texSize 與 smooth 旗標進去，Hermite 那段只有一份。

**為什麼不能只靠 RenderFeature 做**（評估過）：composite 是全螢幕 pass，手上沒有
「哪些 pixel 是牆頂」的資訊，而牆頂／地板的分界是牆頂 sprite 的幾何邊緣、不是光照
網格線（牆頂高度任意，邊緣落在任意位置）。要讓全螢幕 pass 知道就得先把 WallTop
tilemap 畫成 stencil / mask——那本身就需要牆頂專用 pass 與材質，繞回同一個限制，
還多一次 draw 與一張 RT。用 LayerMask 過濾 renderer 也沒用：壓暗是 blend 到已合成
的畫面上，不是逐 renderer 的。

### 14. 光斑形狀的修飾都做在「等效距離」上

`AddDirectLight` 有兩項形狀修飾，共用同一個出口：`value × atten^extraDistance`。

- **圓化補正**（`CircularFalloff`，預設開）：泛洪走 8 方向、距離度量是 octile，
  8 個軸向的 octile 比歐氏短 → 那些方向偏亮，形成八角星。補正是 `extraDistance +=
  euclid − octile`（恆 ≥ 0，純壓暗），開闊處剛好還原成正圓的歐氏衰減，
  繞牆繞路多出來的衰減原樣保留。關掉就看得到八角星。
- **形狀噪點**（`LightShapeNoise`，預設 0 = 關）：`extraDistance += strength × noise`，
  noise 是 `Mathf.PerlinNoise` 取的 −1~1 空間連續值。

**為什麼加在距離而不是亮度**：直接對亮度加噪點會變成雜訊顆粒；加在等效距離上等於
讓「光走到這裡花的距離」有起伏，視覺上是輪廓變不規則，這才是想要的效果。
連續噪點（Perlin）也是必要的，不連續的亂數一樣會變顆粒。

噪點錨在**世界 cell 座標**（`OriginCell + 子格 index / Subdivisions`），與光源位置和
bounds 都無關，所以多盞燈的噪點一致、燈移動時光斑形狀隨位置變化（像地面凹凸）。
`Mathf.PerlinNoise` 在負座標會鏡像、在整數格點恆回 0.5，取樣前加 `NoiseOrigin` 平移避開。

只作用在**直接光**：反彈光本來就糊，加了看不出來還多付成本。
成本是每光源、每子格一次 `PerlinNoise`（限在光源 bbox 內）；若 profiler 上看得到，
改成建 grid 時烘一張噪點表即可（世界錨定，本來就與光源無關）。

### 15. 三個漏光 / 破圖修正（同一批）

**a. 實心格只收南向光。** `Flood` 原本讓光從任何方向進入實心格，但這個投影只畫得出
南面（WallFace 只有南面），同一格的值被當成「北面」和「南面」兩用 → 一格厚的牆會把
北側房間的光透到南側的牆面上（Subdivisions = 1 時整片透，= 2 時上半截透，因為
`FillWallFaces` 用 `Vector3.Max` 蓋不掉北子格已有的值）。改成 `NeighborY[dir] > 0`
才收，語意變成「牆面的光來自它腳下那格地板」。
順帶：`FillWallFaces` 的 `Max` 現在已與直接覆寫等價（上層子格不可能再被點亮），沒動它。
東西向與北向的牆面從此完全不受光，`WallDirectBoost` 對它們也不再作用——那些面本來就
沒被畫出來。**若哪天 WallFace 開始畫側面，這條要一起改。**

**b. 種子視窗要套用與 `Flood` 相同的規則。** 光源被攤成周圍 3×3 的種子，那段迴圈原本
只檢查邊界，沒有斜角檢查也沒有實心檢查，等於一個繞過 `Flood` 所有規則的後門：
光源站在兩房對角相接的夾角格時，斜角種子直接種到牆縫另一側，接著在那邊正常泛洪
→ 整個隔壁房被照亮。斜角條件抽成 `IsDiagonalBlocked` 給兩邊共用，避免再度不同步。

**c. 牆頂 shader 的世界座標必須與 composite 同源。** 牆頂做的是
`× topFactor / screenFactor`，只有兩邊的 `screenFactor` **逐 bit 相等**才會精確抵銷。
原本牆頂用頂點內插的 worldPos、composite 用 `positionCS` 反推，數學上同一點但浮點
差最後幾個 bit；取樣點落在光照貼圖的 texel 邊界時兩者取到不同子格，抵銷失敗
→ 畫面出現 1px 的未壓暗亮線，相機移動時忽隱忽現（Point filter 下最明顯）。
牆頂改成同樣由 `positionCS` 反推即可。**所有做預除補償的 shader 都適用這條**；
`TileLighting/Unlit` 本來就是這樣，sprite 系列仍用內插座標（Immunity 預設 0
不做除法，所以沒發作）——哪天有人把 sprite 的 Immunity 調起來就會中同一個坑。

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

## Demo 物件（`Samples~/Demo/DemoScene`）

- `EmissiveDemo` 底下兩顆對照球：`Glow_Emissive`（`EmissiveGlow.mat`，Immunity 1，
  黑暗中維持原亮度）與 `Glow_Normal`（內建材質，會隨環境明滅）。兩者都是靜止的。
- 讀取某位置亮度做遊戲邏輯（潛行判定等）：光照結果在 `TileLightingSystem._lightBuffer`
  （private），尚無公開取樣 API；需要時加 `SampleLight(Vector3 worldPos)` 做 bilinear
  取樣 + ambient 即與畫面一致（曾討論、未實作）。
