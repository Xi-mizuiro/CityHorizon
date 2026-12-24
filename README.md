# City Horizon · 城市地平线

**Cities: Skylines（城市天际线 1）第一人称物理自由驾驶 Mod**  
当前版本：**0.1.3 测试版（Beta）** · 作者：**Xi-mizuiro** · 许可证：MIT

![City Horizon](docs/screenshots/cockpit-driving.jpg)

City Horizon 给城市天际线 1 加入一套完全独立于原版交通的驾驶体验：自研四轮物理、自动挡、可召唤的专属座驾、程序化座舱、四种视角、键鼠与手柄支持，以及可随时开关的碰撞。它不是把原版车辆交给你开，而是让玩家驾驶一辆“模拟外实体”——原版 AI、市民、物流和城市模拟都不会因为你开车而改变。

> English documentation follows the Chinese section below.

---

## 中文说明

### 它做了什么

- **跟手的物理驾驶**：不使用 Unity `Rigidbody`/WheelCollider，`Update` 读取输入后以约 240Hz 子步推进自研四轮模型：四轮独立悬挂、轮胎侧偏/滑移、抓地、动力分配、自动挡、手刹和随车型适配的发动机曲线。默认偏拟真但不劝退，可以漂移、可以脱离车道自由行驶。
- **专属座驾召唤**：按 `F6` 打开座驾库，从 42 辆原版道路载具（轿车、跑车、SUV、厢式车、公交、货车、救护车、警车等）里选一辆，按镜头注视方向在最近的道路上召唤；找不到道路时落在当前地面。座驾不会注册进原版 `VehicleManager`，不占 AI 交通，也不会被原版系统调度。
- **通用程序化座舱**：仪表台、随转向转动的方向盘、实时速度/转速表、中控屏、A 柱、内后视镜按车型尺寸自动适配，支持调节座椅位置与座舱缩放。
- **四种视角**：座舱 / 引擎盖 / 保险杠 / 车顶追尾，可设置默认视角；按住鼠标右键自由环视，松开自动回正；带加减速俯仰、过弯侧倾、路面颠簸与随速度变化的视野缩放；夜间行驶路灯等光源稳定不发闪。
- **车轮与悬架动画**：从原版车模中拆出四个车轮独立绘制，随车速自转、前轮随转向偏转，各轮随悬挂行程上下压缩回弹，车身随悬挂起伏。
- **两种输入**：键盘（WASD/方向键）与 XInput 手柄自动识别，键鼠和手柄可同时存在。
- **碰撞可开关**：默认开启。开启时建筑、其他车辆和行人会挡住你的座驾，行人阻挡可单独关闭；关闭后全部穿透。碰撞只是几何阻挡——不会推动、损坏或改变任何 AI 车辆与行人，也不会触发投诉、死亡或物流变化。原版 AI 感知不到你的座驾，因此后方驶来的 AI 车会直接穿过你。
- **丰富的可调参数**：F7 设置面板含「驾驶手感」「物理与抓地」「视角相机」「通用与碰撞」四页，覆盖转向灵敏度/最大转角/高速衰减、键盘打方向与回正时间、油门刹车响应、加速与极速缩放、轮胎抓地、悬挂、ABS/TC/ESC、下压力、视野、镜头反馈、座椅偏移、语言等。设置实时生效并自动保存到 `CityHorizon.xml`。
- **中英双语**：界面语言支持自动 / 中文 / English。

### 键位

| 操作 | 键鼠 | 手柄（XInput） |
| --- | --- | --- |
| 油门 | `W` / `↑` | `RT` |
| 刹车 / 倒车 | `S` / `↓` | `LT` |
| 转向 | `A` `D` / `←` `→` | 左摇杆 |
| 手刹 | `Space` | `A` |
| 自由环视 | 按住鼠标右键拖动 | 右摇杆 |
| 切换视角 | `C` | `B` |
| 复位车辆 | `R` | `D-pad ↓` |
| 开关碰撞 | `X` | `X` |
| 下车 | `E` | `Y` |
| 座驾库 | `F6` | `Back` |
| 设置面板 | `F7` | `Start` |

### 安装

**手动安装：**

1. 下载 Release 里的 `CityHorizon.dll`（可选 `icon.png`）。
2. 放进  
   `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\CityHorizon\`
3. 启动游戏，在「内容管理 → 模组」里启用 **City Horizon**。

**创意工坊：** 发布后会提供订阅链接（见 Releases / Steam Workshop 页面）。

**兼容性与注意事项：**

- 适用于 Steam 最新版《Cities: Skylines》（开发与实测版本 1.21.2-f5）。
- 与 **FPSCamera** 可以共存：驾驶时 City Horizon 临时接管主相机与 UI，按 `E` 下车后完整恢复原版相机、视野、阴影和界面。
- 如果同时使用 **IOperateIt** 等带驾驶功能的 Mod，建议先关闭其驾驶功能，避免两套输入/相机同时生效。
- 首发支持原版单节道路载具；铰接卡车、电车、火车、地铁、船和飞机暂未适配。

### 设置与配置

- 配置文件：`%LOCALAPPDATA%\Colossal Order\Cities_Skylines\CityHorizon.xml`
- 游戏内 `F7` 可调所有参数；「重置为默认设置」需要二次确认，避免误清空。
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
Version **0.1.3 Beta** · Author: **Xi-mizuiro** · License: MIT

City Horizon adds a driving experience that is completely separate from the vanilla traffic simulation: its own four-wheel physics, automatic gearbox, summonable personal vehicle, procedural cockpit, four camera views, keyboard + gamepad input, and switchable collision. You do not take over a vanilla vehicle — you drive a "simulation-external entity". Vanilla AI, citizens, logistics and city simulation are never changed by your driving.

### Features

- **Responsive physics handling**: No Unity `Rigidbody` or WheelCollider. Raw input is sampled in `Update`, then a custom four-wheel model is sub-stepped at roughly 240 Hz: independent suspension on all four wheels, tire slip/side force, grip, drive distribution, automatic gearbox, handbrake and vehicle-scaled engine curves. Realistic by default without being punishing — you can drift and leave the lanes freely.
- **Summon your own ride**: Press `F6` to open the garage, pick one of 42 vanilla road vehicles (sedans, sports cars, vans, buses, trucks, ambulances, police cars and more). The car is placed on the nearest road toward what the camera is looking at, or on the terrain below if no road is near. It is never registered in the vanilla `VehicleManager`, takes no AI traffic slot and is never dispatched by the game.
- **Generic procedural cockpit**: Dashboard, steering wheel that rotates with steering, live speed/RPM gauges, center screen, A-pillars and rear-view mirror are auto-fitted to vehicle dimensions, with adjustable seat position and cockpit scale.
- **Four camera views**: Cockpit / hood / bumper / roof chase, with a configurable default. Hold right mouse button to look around and release to recenter; acceleration pitch, cornering roll, road shake and speed-based FOV are included; street lights and other local lights stay stable at night.
- **Wheel and suspension animation**: the four wheels are split out of the vanilla vehicle mesh and drawn separately — they spin with speed, the front wheels follow steering, each wheel compresses and rebounds through its suspension travel, and the body rises and settles with the suspension.
- **Keyboard and gamepad**: WASD/arrow keys plus XInput gamepad auto-detection; both can coexist.
- **Switchable collision**: ON by default. Buildings, other vehicles and pedestrians block your car; pedestrian collision can be turned off separately. Turned OFF, everything is pass-through. Collision is purely geometric — it never pushes, damages or reroutes any AI vehicle or pedestrian, and never triggers complaints, deaths or logistics changes. Vanilla AI cannot see your car, so an AI car approaching from behind will pass through you.
- **Deep tuning**: The `F7` panel has four pages — Handling, Physics & Grip, Camera, General & Collision — covering steering sensitivity/max angle/high-speed attenuation, keyboard steer and return times, throttle/brake response, acceleration and top-speed scales, tire grip, suspension, ABS/TC/ESC, downforce, FOV, camera feedback, seat offsets and language. Changes apply live and auto-save to `CityHorizon.xml`.
- **Bilingual UI**: Auto / 中文 / English.

### Controls

| Action | Keyboard & mouse | Gamepad (XInput) |
| --- | --- | --- |
| Throttle | `W` / `↑` | `RT` |
| Brake / reverse | `S` / `↓` | `LT` |
| Steering | `A` `D` / `←` `→` | Left stick |
| Handbrake | `Space` | `A` |
| Free look | Hold right mouse button and drag | Right stick |
| Cycle camera | `C` | `B` |
| Reset vehicle | `R` | `D-pad ↓` |
| Toggle collision | `X` | `X` |
| Exit vehicle | `E` | `Y` |
| Garage | `F6` | `Back` |
| Settings | `F7` | `Start` |

### Installation

**Manual:**

1. Download `CityHorizon.dll` from the latest release (optionally `icon.png`).
2. Copy it to  
   `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\CityHorizon\`
3. Launch the game and enable **City Horizon** under Content Manager → Mods.

**Steam Workshop:** a link will be provided on the Releases / Workshop page once published.

**Compatibility notes:**

- Built for the latest Steam version of Cities: Skylines (developed and tested on 1.21.2-f5).
- Coexists with **FPSCamera**: City Horizon temporarily takes over the main camera and UI while driving and fully restores the vanilla camera, FOV, shadows and UI when you exit with `E`.
- If you use **IOperateIt** or another mod with driving controls, disable its driving feature first so the two input/camera stacks do not fight.
- First release supports single-body vanilla road vehicles. Articulated trucks, trams, trains, metro, ships and planes are not adapted yet.

### Settings and configuration

- Config file: `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\CityHorizon.xml`
- Adjust everything in-game with `F7`. "Reset to defaults" asks for confirmation so settings are not wiped by accident.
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