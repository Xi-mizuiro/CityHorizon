# City Horizon · 城市地平线

**Cities: Skylines（城市天际线 1）第一人称物理自由驾驶 Mod**  
当前版本：**0.5.0 测试版（Beta）** · 作者：**Xi-mizuiro** · 许可证：MIT

City Horizon 给城市天际线 1 加入一套完全独立于原版交通的驾驶体验：自研四轮物理、自动挡、可召唤的专属座驾、程序化座舱、地图与导航、十种视角、键鼠与手柄支持，以及可随时开关的碰撞。它不是把原版车辆交给你开，而是让玩家驾驶一辆“模拟外实体”——原版 AI、市民、物流和城市模拟都不会因为你开车而改变。

> English documentation follows the Chinese section below.

---

## 中文说明

### 它做了什么

- **跟手的物理驾驶**：不使用 Unity `Rigidbody`/WheelCollider，`Update` 读取输入后以约 240Hz 子步推进自研四轮模型：四轮独立悬挂、轮胎侧偏/滑移、抓地、动力分配、自动挡、手刹和随车型适配的发动机曲线。默认偏拟真但不劝退，可以漂移、可以脱离车道自由行驶。
- **专属座驾召唤（鼠标精确选点）**：按 `F9` 打开座驾库，从 42 辆原版道路载具（轿车、跑车、SUV、厢式车、公交、货车、救护车、警车等，车库列表与搜索均为中文车型名）里选一辆并点击「选择位置」，随后在地图上用鼠标指定召唤点：半透明原车模 + 朝向箭头实时跟随指针，指到道路自动吸附到行车道中心并顺路摆正，指到地面则精确落在地形上；任何深度的水面（包括浅水、高于海平面的湖泊与河流，并按整辆车轮廓采样）和建筑物会变红并禁止确认；`Q`/`E` 旋转车头（选点期间不会带动原版镜头旋转），左键确认，`Esc` 或右键单击取消，滚轮缩放与地图平移/旋转照常可用。座驾不会注册进原版 `VehicleManager`，不占 AI 交通，也不会被原版系统调度。
- **通用程序化座舱**：仪表台、随转向转动的方向盘、实时速度/转速表、中控屏、A 柱、内后视镜按车型尺寸自动适配，支持调节座椅位置与座舱缩放。
- **原版风格全新界面**：重做全部界面（`F9` 座驾车库、`F10` 设置面板、驾驶 HUD、鼠标选点提示、Toast 与待机提示），炭灰蓝半透明面板配原版钢蓝/天蓝强调色与柔和投影；设置面板为左侧竖向图标导航 + 右侧内容卡片，车库带车型分类图标徽章与图标筛选按钮，滑块、开关、键帽、数值胶囊全部改为统一的自绘圆角控件，中英双语排版一并重新校对。
- **十种视角**：小键盘 `1` 座舱 / `2` 引擎盖 / `3` 保险杠 / `4` 追尾 / `5` 车顶 / `6` 贴近追尾 / `7` 航拍 / `8` 侧拍 / `9` 车轮 / `0` 环绕，按 `C` 循环或小键盘数字键直选，可在设置里指定默认视角。所有外部视角都会对地形、路面、路缘、高架和桥面做地面钳制与悬臂扫掠，相机不会再穿进地面或桥面；钳制以车辆自身所在的路面层级为参照，经过立交、高架、天桥下方时头顶的桥面不会被当成地面把视角顶起来；按住鼠标右键或方向键 `←→↑↓` 可自由环视（追尾类、航拍、侧拍、环绕会随之改变机位角度/高度），松开自动回正（方向键环视速度可在设置中调节）；带加减速俯仰、过弯侧倾、追尾入弯视线、路面颠簸与随速度变化的视野缩放；夜间行驶路灯等光源稳定不发闪。下车时镜头约 0.45 秒平滑过渡，座驾同时半透明渐隐消失（「原地 · 贴近驾驶」模式下的镜头过渡也不再裁掉近处地面）；可在 F10「视角相机」选择退出后镜头「恢复原位」「原地 · 地图镜头（保留开车前的地图角度与缩放，中心跟到车终点）」或「原地 · 贴近驾驶（朝向贴合下车时的驾驶画面）」。
- **车轮与悬架动画**：从原版车模中拆出四个车轮独立绘制，旋转轴心对准实测轮毂圆心（不再偏心抖动），随车速自转、前轮随转向偏转，各轮随悬挂行程上下压缩回弹，车身随悬挂起伏。
- **地图与导航（M）**：按 `M` 打开全城地图：深色底图由当前城市的真实路网、水体、陆地、建筑轮廓、步行路径与城市边界实时生成（4096×4096 分帧重建，城市扩建或切图后自动刷新）。点击任意道路即可把目的地钉在最近车道上，A* 按真实车道方向规划路线——单行道不逆行、路口按实际连接转向，不可达时会明确提示并自动重试；地图与小地图同步显示高亮路线、目的地、转向箭头、剩余距离、预计时间与到达提示，偏离路线约 30 米自动重算。地图支持滚轮缩放、左键拖拽平移、「回到车辆」「全城」按钮与右键快速清除目的地；驾驶时打开地图会自动刹停并保持，关闭即恢复。驾驶画面左下角另有圆角方形小地图：默认车头朝上（可切换固定北向），随车速自动缩放（可关闭），大小可调，已驶过的路线自动隐藏。目的地与路线在多次上下车之间保留；F10 新增第 6 页「导航与地图」，地图面板内也可切换建筑轮廓与小地图选项。
- **键位可完全重绑 + 驾驶时接管冲突键**：键盘（默认 `WASD`）、退出（默认 `Esc`）、手刹（默认空格）、视角（默认小键盘 `0`–`9`）等所有驾驶按键都能在 F10「键位」页重绑，带冲突检测（已被占用的键会提示占用者并拒绝）与一键恢复默认。与原版共用的键（空格暂停、`1/2/3` 模拟速度、`Esc` 暂停菜单）在驾驶时自动屏蔽原版功能、只响应驾驶；退出驾驶或打开面板后原版行为立即恢复。`Esc` 每次只退一层：取消改键 → 关闭当前面板 → 退出驾驶，绝不会连带弹出原版暂停菜单。XInput 手柄自动识别，键鼠和手柄可同时存在。
- **碰撞可开关**：默认开启。开启时建筑、其他车辆和行人会挡住你的座驾，行人阻挡可单独关闭；关闭后全部穿透。碰撞只是几何阻挡——不会推动、损坏或改变任何 AI 车辆与行人，也不会触发投诉、死亡或物流变化。原版 AI 感知不到你的座驾，因此后方驶来的 AI 车会直接穿过你。
- **丰富的可调参数**：F10 设置面板含「驾驶手感」「物理与抓地」「视角相机」「键位」「通用与碰撞」「导航与地图」六页，覆盖转向灵敏度/最大转角/高速衰减、键盘打方向与回正时间、油门刹车响应、加速与极速缩放、轮胎抓地、悬挂、ABS/TC/ESC、下压力、视野、外部视角 FOV、追尾距离/高度、入弯视线、镜头反馈、退出驾驶视角、座椅偏移、键位、小地图开关/朝向/自动缩放/大小、建筑轮廓、语言等。设置实时生效并自动保存到 `CityHorizon.xml`；面板打开时鼠标滚轮只滚动面板列表，不会再穿透去缩放背后的游戏镜头。
- **中英双语**：界面语言支持自动 / 中文 / English。

### 键位

| 操作 | 键盘（默认，可在 F10「键位」页重绑） | 手柄（XInput，固定） |
| --- | --- | --- |
| 油门 | `W` | `RT` |
| 刹车 / 倒车 | `S` | `LT` |
| 转向 | `A` `D` | 左摇杆 |
| 手刹 | `Space`（驾驶时屏蔽原版暂停） | `A` |
| 自由环视 | 按住鼠标右键拖动，或按住方向键 `←→↑↓`（固定） | 右摇杆 |
| 切换视角 | `C`（循环）/ 小键盘 `1`–`9`、`0`（直选十个视角） | `B` |
| 复位车辆 | `R` | `D-pad ↓` |
| 开关碰撞 | `X` | `X` |
| 退出驾驶 | `Esc` | `Y` |
| 座驾库 | `F9` | `Back` |
| 设置面板 | `F10` | `Start` |
| 城市地图 / 导航 | `M` | —（仅键盘，可重绑） |

> 小键盘 `1`–`0` 依次对应座舱、引擎盖、保险杠、追尾、车顶、贴近追尾、航拍、侧拍、车轮、环绕；主键盘 `1/2/3` 留给原版模拟速度。打开车库或设置面板时原版快捷键照常可用（改键捕获期间除外）。默认键位避开了原版占用的 F 键（`F1` 快速保存、`F5` 面板刷新、`F7` 错误信息输出、`F12` 截图）：座驾库放在 `F9`、设置面板放在 `F10`，所以按 `F7` 照常打开原版「错误信息输出」窗口，互不干扰。`M` 打开地图时 `Esc` 只关闭地图，不会连带退出驾驶或弹出暂停菜单。

### 安装

**手动安装：**

1. 下载 Release 里的 `CityHorizon.dll`（可选 `icon.png`）。
2. 放进  
   `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\CityHorizon\`
3. 启动游戏，在「内容管理 → 模组」里启用 **City Horizon**。

**创意工坊：** 发布后会提供订阅链接（见 Releases / Steam Workshop 页面）。

**兼容性与注意事项：**

- 适用于 Steam 最新版《Cities: Skylines》（开发与实测版本 1.21.2-f5）。
- 与 **FPSCamera** 可以共存：驾驶时 City Horizon 临时接管主相机与 UI，按 `Esc` 退出驾驶后完整恢复原版相机、视野、阴影和界面。
- 如果同时使用 **IOperateIt** 等带驾驶功能的 Mod，建议先关闭其驾驶功能，避免两套输入/相机同时生效。
- 首发支持原版单节道路载具；铰接卡车、电车、火车、地铁、船和飞机暂未适配。

### 设置与配置

- 配置文件：`%LOCALAPPDATA%\Colossal Order\Cities_Skylines\CityHorizon.xml`
- 游戏内 `F10` 可调所有参数；「重置为默认设置」需要二次确认，避免误清空。
- 极速尺度默认 1.0×（轿车约 160 km/h、公交约 90 km/h、卡车约 85 km/h），可在设置中调整到 0.4×–4×

### 从源码构建

需要 .NET SDK（工程目标框架 `net35`，通过 NuGet 引用参考程序集）。

```powershell
dotnet build src/CityHorizon/CityHorizon.csproj -c Release
```

默认游戏目录为 `E:\SteamLibrary\steamapps\common\Cities_Skylines`，可在 `CityHorizon.csproj` 中修改 `<GameDir>`。构建产物会输出到 `artifacts/`，并自动复制到本机 Mods 目录（可在 csproj 的 `DeployArtifacts` 目标中关闭）。

### 已知限制

- 座舱是按车型尺寸自动生成的通用程序化座舱，不是每辆车单独建模的内饰。
- 碰撞只阻挡玩家车，不模拟推挤与损坏；AI 车辆从后方驶来时会穿过玩家车。
- 不要求也不支持方向盘外设。
- 目前未支持铰接车辆、轨道车辆、船和飞机。

### 致谢

- 相机接管与恢复的思路上参考了 MIT 开源的 **FPSCamera** 项目及其贡献者；City Horizon 的驾驶相机、物理、座舱与 UI 均为原创实现。
- 感谢所有使用与反馈的玩家。

---

## English

**A first-person physics driving mod for Cities: Skylines (1).**  
Version **0.5.0 Beta** · Author: **Xi-mizuiro** · License: MIT

City Horizon adds a driving experience that is completely separate from the vanilla traffic simulation: its own four-wheel physics, automatic gearbox, summonable personal vehicle, procedural cockpit, city map and navigation, ten camera views, keyboard + gamepad input, and switchable collision. You do not take over a vanilla vehicle — you drive a "simulation-external entity". Vanilla AI, citizens, logistics and city simulation are never changed by your driving.

### Features

- **Responsive physics handling**: No Unity `Rigidbody` or WheelCollider. Raw input is sampled in `Update`, then a custom four-wheel model is sub-stepped at roughly 240 Hz: independent suspension on all four wheels, tire slip/side force, grip, drive distribution, automatic gearbox, handbrake and vehicle-scaled engine curves. Realistic by default without being punishing — you can drift and leave the lanes freely.
- **Summon your own ride (mouse-picked spawn)**: Press `F9` to open the garage, pick one of 42 vanilla road vehicles (sedans, sports cars, vans, buses, trucks, ambulances, police cars and more — listed and searchable by their Chinese names) and click "Place". A translucent preview of the chosen vehicle plus a heading arrow then follows the mouse cursor on the map: pointing at a road snaps to the nearest driving-lane centre along the lane, pointing at terrain drops exactly on that ground point, while water at any depth (including shallow water and lakes/rivers above sea level, sampled over the whole vehicle footprint) and buildings turn red and refuse confirmation. `Q` / `E` rotate the heading (without rotating the vanilla camera), LMB confirms, `Esc` or a right-click cancels, and scrolling/panning/rotating the map still works. The car is never registered in the vanilla `VehicleManager`, takes no AI traffic slot and is never dispatched by the game.
- **Generic procedural cockpit**: Dashboard, steering wheel that rotates with steering, live speed/RPM gauges, center screen, A-pillars and rear-view mirror are auto-fitted to vehicle dimensions, with adjustable seat position and cockpit scale.
- **Redesigned vanilla-style interface**: Every screen has been rebuilt — the `F9` garage, `F10` settings panel, driving HUD, mouse-pick placement card, toasts and the idle hint — with charcoal-blue translucent panels, vanilla steel-blue / sky-blue accents and soft drop shadows. Settings now use a vertical icon navigation rail beside a content card; the garage adds colour-coded vehicle-class badges and icon filter chips; sliders, toggles, keycaps and value pills share one set of custom rounded controls, and both Chinese and English layouts were re-checked for clipping.
- **Ten camera views**: Numpad `1` Cockpit / `2` Hood / `3` Bumper / `4` Chase / `5` Roof / `6` Close Chase / `7` Drone / `8` Side / `9` Wheel / `0` Orbit — press `C` to cycle or the numpad keys to jump straight to one, and pick a default in the settings. Every exterior view clamps against the terrain, road deck, kerbs, elevated ramps and bridges (with a boom sweep for the orbiting views), so the camera never clips through the ground or a bridge deck any more. The clamp is anchored to the road level the car itself is on, so driving under an interchange, overpass or footbridge never treats the deck overhead as ground and lifts the camera. Hold the right mouse button or the arrow keys (`←→↑↓`) to look around (chase-family, drone, side and orbit cameras shift their position/height with the look angle) and release to recenter (arrow-key look speed is adjustable in the settings). Acceleration pitch, cornering roll, look-into-turn for chase cameras, road shake and speed-based FOV are included; street lights and other local lights stay stable at night. Exiting the vehicle blends the camera over ~0.45 s while the car fades out smoothly (and the "Stay · Driving-like" exit blend no longer clips the nearby ground); `F10` → Camera offers three exit-camera modes: "Restore original", "Stay · Map camera" (keeps the pre-drive map angle/zoom, centred on where the car ended) and "Stay · Driving-like" (heading/pitch close to the last driving frame).
- **Wheel and suspension animation**: the four wheels are split out of the vanilla vehicle mesh and drawn separately — each spins around its fitted wheel-hub centre (no more off-centre wobble) with speed, the front wheels follow steering, each wheel compresses and rebounds through its suspension travel, and the body rises and settles with the suspension.
- **Map and navigation (`M`)**: press `M` for the city map. Its dark basemap is rendered from the live city — real road network, water, land, building footprints, pedestrian paths and city boundary — into a 4096×4096 texture, rebuilt in time-sliced steps and refreshed automatically as the city grows or changes. Click any road to pin a destination on the nearest lane; an A* router follows real lane directions (no driving the wrong way down one-way streets, turns only where lanes actually connect), reports unreachable destinations clearly and retries automatically. The map and minimap both show the highlighted route, destination, turn arrow, remaining distance, ETA and arrival notice; leaving the route by about 30 m reroutes automatically. Scroll to zoom, drag to pan, use "Center car" / "Whole city", or right-click to clear the destination. Opening the map while driving brakes the car to a stop and holds it there until the map is closed. A rounded-square minimap sits in the bottom-left of the driving HUD: heading-up by default (switchable to fixed north-up), auto-zooming with speed (can be turned off) with adjustable size, and hiding the part of the route already driven. Destination and route survive leaving and re-entering the car; the `F10` panel gains a sixth tab, "Navigation & Map", and the map panel can also toggle building footprints and minimap options.
- **Fully rebindable keys + conflict takeover while driving**: every driving key — keyboard (`WASD` by default), exit (`Esc`), handbrake (`Space`), view keys (Numpad `0`–`9`) and more — can be rebound on the `F10` → Keys page, with conflict detection (a key already in use names its owner and is rejected) and one-click restore of defaults. Keys shared with the base game (Space pause, `1/2/3` simulation speed, `Esc` pause menu) have the vanilla action automatically suppressed while driving and only drive the car; exiting the vehicle or opening a panel restores vanilla behaviour immediately. `Esc` always peels exactly one layer: cancel rebinding → close the open panel → exit driving — it never drags the vanilla pause menu along. XInput gamepad auto-detection remains; keyboard/mouse and gamepad can coexist.
- **Switchable collision**: ON by default. Buildings, other vehicles and pedestrians block your car; pedestrian collision can be turned off separately. Turned OFF, everything is pass-through. Collision is purely geometric — it never pushes, damages or reroutes any AI vehicle or pedestrian, and never triggers complaints, deaths or logistics changes. Vanilla AI cannot see your car, so an AI car approaching from behind will pass through you.
- **Deep tuning**: The `F10` panel has six pages — Driving, Physics & Grip, Camera, Keys, General & Collision, Navigation & Map — covering steering sensitivity/max angle/high-speed attenuation, keyboard steer and return times, throttle/brake response, acceleration and top-speed scales, tire grip, suspension, ABS/TC/ESC, downforce, FOV, exterior FOV, chase distance/height, look-into-turn, camera feedback, exit camera mode, seat offsets, key bindings, minimap toggle/heading/auto-zoom/size, building footprints and language. Changes apply live and auto-save to `CityHorizon.xml`. While a panel is open the mouse wheel only scrolls its list — it never leaks through to zoom the game camera behind it.
- **Bilingual UI**: Auto / 中文 / English.

### Controls

| Action | Keyboard (defaults; rebind on `F10` → Keys) | Gamepad (XInput, fixed) |
| --- | --- | --- |
| Throttle | `W` | `RT` |
| Brake / reverse | `S` | `LT` |
| Steering | `A` `D` | Left stick |
| Handbrake | `Space` (vanilla pause suppressed while driving) | `A` |
| Free look | Hold right mouse button and drag, or hold the arrow keys `←→↑↓` (fixed) | Right stick |
| Cycle / pick camera | `C` (cycle) / Numpad `1`–`9`, `0` (direct, ten views) | `B` |
| Reset vehicle | `R` | `D-pad ↓` |
| Toggle collision | `X` | `X` |
| Exit vehicle | `Esc` | `Y` |
| Garage | `F9` | `Back` |
| Settings | `F10` | `Start` |
| City map / navigation | `M` | — (keyboard only; rebindable) |

> Numpad `1`–`0` map to Cockpit, Hood, Bumper, Chase, Roof, Close Chase, Drone, Side, Wheel and Orbit; the main-row `1/2/3` remain the vanilla simulation speed keys. Vanilla shortcuts stay available while the garage or settings panel is open (except while capturing a new key). The default bindings avoid the F-row keys the base game uses (`F1` quick save, `F5` panel refresh, `F7` debug output, `F12` screenshot): Garage sits on `F9` and Settings on `F10`, so `F7` still opens the vanilla "Debug Output" (error log) window and nothing collides. While the map is open, `Esc` only closes the map — it does not exit driving or pull up the pause menu.

### Installation

**Manual:**

1. Download `CityHorizon.dll` from the latest release (optionally `icon.png`).
2. Copy it to  
   `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\CityHorizon\`
3. Launch the game and enable **City Horizon** under Content Manager → Mods.

**Steam Workshop:** a link will be provided on the Releases / Workshop page once published.

**Compatibility notes:**

- Built for the latest Steam version of Cities: Skylines (developed and tested on 1.21.2-f5).
- Coexists with **FPSCamera**: City Horizon temporarily takes over the main camera and UI while driving and fully restores the vanilla camera, FOV, shadows and UI when you exit with `Esc`.
- If you use **IOperateIt** or another mod with driving controls, disable its driving feature first so the two input/camera stacks do not fight.
- First release supports single-body vanilla road vehicles. Articulated trucks, trams, trains, metro, ships and planes are not adapted yet.

### Settings and configuration

- Config file: `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\CityHorizon.xml`
- Adjust everything in-game with `F10`. "Reset to defaults" asks for confirmation so settings are not wiped by accident.
- Top-speed scale defaults to 1.0× (about 160 km/h for sedans, 90 km/h for buses, 85 km/h for trucks) and is adjustable from 0.4× to 4×.

### Building from source

Requires the .NET SDK (the project targets `net35` using reference assemblies from NuGet).

```powershell
dotnet build src/CityHorizon/CityHorizon.csproj -c Release
```

The default game directory is `E:\SteamLibrary\steamapps\common\Cities_Skylines`; change `<GameDir>` in `CityHorizon.csproj` if yours differs. Build output goes to `artifacts/` and is also copied into your local Mods folder (remove the `DeployArtifacts` target in the csproj if you do not want that).

### Known limitations

- The cockpit is a generic procedural interior auto-fitted to vehicle size, not a per-vehicle modeled interior.
- Collision only blocks your car; there is no pushing or damage simulation, and AI vehicles approaching from behind pass through your car.
- Steering-wheel peripherals are neither required nor supported.
- Articulated vehicles, rail vehicles, ships and planes are not supported yet.

### Credits

- The camera takeover/restore approach was inspired by the MIT-licensed **FPSCamera** project and its contributors. City Horizon's driving camera, physics, cockpit and UI are original implementations.
- Thanks to everyone who plays and gives feedback.

### License

MIT © 2026 Xi-mizuiro — see [LICENSE](LICENSE).
