<div align="center">

<img src="docs/icon.png" width="108" alt="City Horizon icon">

# City Horizon

**Drive your own car in *Cities: Skylines* (1).**

[![Version](https://img.shields.io/badge/version-0.17.11%20Beta-2f81f7?style=flat-square)](https://github.com/Xi-mizuiro/CityHorizon/releases)
![Game](https://img.shields.io/badge/Cities%3A%20Skylines-1.21.2--f5-4c8bf5?style=flat-square)
![License](https://img.shields.io/badge/license-MIT-3da639?style=flat-square)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Steam-6e7681?style=flat-square)

[中文 README](README.md) · [Latest release](https://github.com/Xi-mizuiro/CityHorizon/releases)

</div>

---

City Horizon is a first-person physics driving mod for *Cities: Skylines* (1). You drive a "simulation-external entity" that lives entirely outside the vanilla traffic system: custom multi-wheel physics (four-wheel plus two/three-wheel), rail vehicles, automatic gearbox, mouse-picked vehicle summoning, a city map with navigation, and ten camera views — while vanilla AI, citizens, logistics and the city simulation keep running untouched.

## ✨ The 30-second tour

- 🚗 **Real first-person driving**: custom multi-wheel physics at ~240 Hz sub-steps — independent suspension, two-wheeler lean and trike stability, tire grip and slip, automatic D/R gearbox, handbrake, ABS/TC/ESC. Drift if you like, leave the lane whenever you want, and leave fading tire marks with a light puff of tire smoke while drifting or handbraking.
- 🚲 **Two- and three-wheelers**: the vanilla Scooter (2-wheel) and Personal Electric Transport Ride (3-wheel) join the garage with a dedicated rider camera, a unified 2/3-Wheel (riding) filter and Chinese names; single-track physics leans into corners and straight braking or lock-up stays composed.
- 🚆 **Rail vehicles**: a dedicated Rail filter in the `F9` garage adds the 11 loaded rail vehicles — metro trains (Metro plus 01–04, with long/short variants), the intercity train, cargo trains (including 02) and the classic train; full consists follow real tracks, pick their way through switches and snap to the matching track centreline with a whole-consist preview.
- 🪑 **Hand-built first-person cockpit**: dual analogue gauges, a frameless centre digital display, a unified black-glass centre panel and rear-view mirror, wrapped around a modern three-spoke wheel. Needles carry critically damped inertia so the tach sweeps smoothly on shifts instead of snapping, and the cabin scales to fit each vehicle. The centre screen shows a live clock that can follow your PC's real time or the city's game clock (`T` or the settings page), with a smooth switch animation. Lit cabin materials follow the day/night environment and dim naturally under bridges, in tunnels or in building shade (screens, gauges and button backlights are unaffected); long low-sun shadows are weighted by sun height so dusk does not darken the cabin without a visible shadow. At night nearby street lamps cast a soft lift over the cabin, adjustable in `F10` → Camera along with its on/off switch (default 150%, range 0–300%). Buses, trucks and rail stock get a separate simplified cab.
- 🪄 **Summon your ride with the mouse**: pick a vanilla four-wheeler, one of the two/three-wheelers or a rail vehicle in the `F9` garage; a translucent preview and heading arrow follow the cursor. Roads snap to lane centres (rail stock snaps to the centreline of its matching track), terrain drops exactly under the pointer, water and buildings turn red and refuse placement.
- 🗺️ **City map & navigation**: press `N` for a live dark basemap of your city, click any road to set a destination, and let lane-aware A* routing guide you; auto-reroutes when you leave the route, with a rounded-square minimap along for the ride.
- 🛣️ **3D road guide**: a soft sky-blue light ribbon runs down the centre of your driving lane with sparse flowing light shuttles pointing to the destination by default, switchable to classic chevrons in the settings; it shifts to amber as a turn approaches, and a gentle pulsing halo marks the arrival point. Toggle it on its own and tune its length and brightness in `F10` → Navigation & Map.
- 🎥 **Ten camera views**: Cockpit, Hood, Bumper, Chase, Roof, Close Chase, Drone, Side, Wheel and Orbit. Ground clamping and boom sweeps keep the camera out of terrain, driving under overpasses never lifts it by mistake, and street lights stay stable at night.
- ⌨️ **Everything rebindable**: `WASD`, handbrake, views, `N` and the screen clock toggle `T` can all be rebound on `F10` → Keys, with conflict detection and one-click defaults. Keys shared with the base game (`Space`, `Esc`, …) are taken over while driving, and Cinematic Camera Extended's UI hotkey (`C`) is temporarily suspended while driving; both are handed back on exit.
- 🎨 **Vanilla-flavoured interface**: the `F9` garage, six-page `F10` settings panel and driving HUD are all redesigned — charcoal-blue translucent panels with vanilla steel-blue accents, available in Chinese and English. While idle, a draggable round entry button matching the native mod buttons sits in the right-hand Esc column (turns white with a dark glyph on hover), with an option to fold it into the Unified UI panel; speed and gear readouts roll per digit with smooth vertical slide/fade transitions, toggleable separately in `F10` → Camera → HUD Motion.

## 🚀 Quick start

**Install in three steps**

1. Download `CityHorizon.dll` from [Releases](https://github.com/Xi-mizuiro/CityHorizon/releases) (optionally `icon.png`).
2. Copy it to `%LOCALAPPDATA%\Colossal Order\Cities_Skylines\Addons\Mods\CityHorizon\`.
3. Launch the game and enable **City Horizon** under Content Manager → Mods.

**First drive in three steps**

1. Press `F9`, choose a vehicle, click **Place**, then click a spot in the world (`Q`/`E` rotate, LMB confirms, RMB cancels).
2. `W`/`S` throttle and brake, `A`/`D` steer; `C` or the numpad switches views; `Esc` gets out.
3. Press `N` and click any road to set a destination — the turn card and minimap guide you there.

> Not on Steam Workshop yet — install manually. Supports vanilla single-body road vehicles plus 11 rail vehicles (metro trains, intercity train, cargo trains and the classic train); articulated road vehicles, ships and planes are not supported yet. Coexists with FPSCamera and Cinematic Camera Extended (`C` no longer opens its UI while driving); if you use IOperateIt or similar mods, turn off their driving feature first.

## 🎮 Controls

| Action | Keyboard (defaults; rebind on `F10` → Keys) | Gamepad (XInput) |
| --- | --- | --- |
| Throttle / brake & reverse | `W` / `S` | `RT` / `LT` |
| Steering | `A` / `D` | Left stick |
| Handbrake | `Space` (vanilla pause suppressed while driving) | `A` |
| Free look | Hold RMB and drag, or arrow keys `←` `→` `↑` `↓` | Right stick |
| Cycle / pick camera | `C` cycle / Numpad `1`–`9`, `0` direct | `B` |
| Reset / toggle collision | `R` / `X` | `D-pad ↓` / `X` |
| Exit vehicle | `Esc` (peels one layer at a time) | `Y` |
| City map / navigation | `N` (rebindable) | — |
| Screen clock source | `T` (rebindable) | — |
| Cruise control / speed limiter | `G` / `H` (rebindable) | `LB` / `RB` |
| Cruise / limit target ±5 | `[` / `]` (rebindable) | `D-pad ←` / `D-pad →` |
| Garage / settings | `F9` / `F10` | `Back` / `Start` |

> Numpad `1`–`0` map to Cockpit, Hood, Bumper, Chase, Roof, Close Chase, Drone, Side, Wheel and Orbit; main-row `1`/`2`/`3` stay as vanilla simulation speed. Default bindings avoid the vanilla F-row keys (`F1` quick save, `F5` refresh, `F7` debug output, `F12` screenshot).
>
> Vehicle reset: tap `R` to reset in place immediately; double-tap within ~0.35 s to snap onto the centreline of the nearest drivable lane and clear vehicle state (rail vehicles still reset along their track). The first tap's toast also reminds you that double-tap returns to the nearest road.

## 🧩 Feature details

<details>
<summary><b>🚗 Handling & physics</b></summary>

- No Unity `Rigidbody` / `WheelCollider`: raw input is sampled in `Update` and a custom multi-wheel model is sub-stepped at ~240 Hz — independent suspension, two-wheeler lean, trike rollover protection, tire slip/side force, grip, drive distribution, automatic gearbox, handbrake and vehicle-scaled engine curves.
- Realistic by default without being punishing: drift and leave the lanes freely; ABS / TC / ESC and downforce are tunable.
- Wheel animation: the four wheels are split out of the vanilla mesh and drawn separately, spinning around their fitted hub centre (no off-centre wobble); front wheels follow steering and every wheel compresses and rebounds with its suspension while the body rises and settles.
- Stock vehicle lights: the driven vehicle uses the vanilla paint and light shader, lighting the `_ACIMap` headlights, tail / brake lamps and indicators, rail head / tail lamps and night window lights, plus ambulance / police / fire-truck strobes. Brake lamps follow the actual brake pedal only (0.08 on / 0.04 release hysteresis); ABS, TCS, ESC, collisions, slopes and engine braking never switch them on. `F10` → Driving → Vehicle Lights can disable all vehicle lamps (keeps the stock paint material and simply zeroes the light state), and offers "Brake lamps with handbrake" separately (off by default, also applies to panel auto-hold). "Keep lights flashing while paused" is on by default: turn signals and emergency strobes keep their normal cadence while the city is paused, and turning it off restores vanilla frozen lights.
- Tire effects: only real side-slip drifts or handbrake-locked rear wheels leave marks and a light puff of white smoke. Marks hug the actual ground height, are occluded by cars and buildings, and fade out over ~42 s (the oldest segment is overwritten when a wheel's ring buffer fills); they also appear on grass and terrain, slightly fainter. Toggle marks and smoke separately and tune mark strength (20–100%) in `F10` → Camera → Tire Effects.
- Speed assists: `G` toggles cruise control (available at ≥20 km/h, targets the current speed; hold throttle to temporarily accelerate and release to resume; brake, handbrake, panels, reset or exiting disengage it), `H` toggles the speed limiter (starts at the current speed as-is, or reuses the last target when stationary; normal throttle cannot exceed it and downhill overspeed gets a gentle automatic service brake); `[` / `]` adjust the target by ±5 km/h. They are mutually exclusive, rebindable, and supported for rail vehicles with softer automatic control. A small HUD pill above the speed card shows cyan "CRUISE" or amber "LIMIT" and gives a subtle pulse when the target changes.
- Focus-loss pause: `F10` → Driving → Pause & Background adds "Pause your own vehicle while the window is unfocused" (on by default). Alt-Tab, minimizing or clicking another window freezes only your own vehicle while the city simulation keeps running; returning resumes it, without touching the existing lights, camera or panel-pause logic.

</details>

<details>
<summary><b>🪑 Hand-built cockpit</b></summary>

- Modern three-spoke wheel: compact shield-shaped airbag pad, satin trim and side-spoke key panels; it turns with steering input.
- Dual analogue dials: tachometer left, speedometer right, with printed scales and an amber-red redline. The frameless piano-black centre display shows gear, speed and clock with its full `82 × 55 mm` canvas visible, no longer clipped by a bezel.
- Unified centre panel: the centre screen and vent share one `245 × 193 mm` piano-black glass slab framed by a single `4.5 mm` dark graphite lip. The vent has five `2 mm` slats plus one flush dark slider on the middle slat; the brow bar, outer cyan strip and redundant bright frames are gone. The rear-view mirror and both side vents keep solid satin bezels fitted to the dash surface, and the shifter base carries a solid satin trim frame.
- Closed lower cabin: footwell, firewall, side walls, rear bulkhead plus a raised domed headliner, rear quarter panels and rear window are fully modelled; low-eye vehicles (such as the Sports-car) lift the whole cockpit automatically so the carpet stays at least `0.24 m` above the road. Looking around no longer exposes the ground, the camera lifts by the same amount to keep the view unchanged, and high speed or wide FOV no longer reveals gaps at the roof or rear quarters. The cockpit is drawn by a separate overlay camera with a much closer near plane, so door cards, side walls and the rear bulkhead are no longer sliced open when looking around or over your shoulder.
- Live centre-screen clock: follows your PC's local time by default; switch it to the current city's game clock in `F10` → Camera → Center Screen Clock (or press `T` while driving) and the digital cluster clock follows too. City time follows the actual day/night clock that drives sunrise, sunset and street lights (fixed at 12:00 when the day/night cycle is disabled). Switching plays a ~0.3 s hand-off — the old time lifts and fades out while the new one slides into place — then returns to zero per-frame redraws, updating the texture only when the minute or source changes.
- Needle motion: driven by true speed and RPM through critically damped springs — brisk rise, slightly slower tach fall and light speedometer damping — so shifts glide instead of teleporting. LCD and HUD numbers stay instantaneous.
- Passenger cars share this detailed cabin, scaled to fit body size; buses, trucks and rail stock use a separate simplified cab (windshield frame, dashboard, centre console and a single speed/gear screen, with no car steering wheel), also with raised roofs, lapped pillars, rear bulkheads and rear windows.

</details>

<details>
<summary><b>🪄 Summon your own ride (mouse-picked spawn)</b></summary>

- The `F9` garage lists vanilla four-wheel road vehicles (sedans, sports cars, SUVs, vans, buses, trucks, ambulances, police cars and more), two/three-wheelers (Scooter and Personal Electric Transport Ride) and rail stock (metro trains 01–04 with long/short variants, the intercity train, cargo trains including 02, and the classic train — 11 vehicles), with Chinese names, class badges and filters (two- and three-wheelers are grouped under 2/3-Wheel); the search box accepts Chinese, full pinyin, pinyin initials and English names, including space-separated terms and model numbers; while searching, Enter leaves the search box and keeps the query, while Esc leaves it and clears the query (keys go to the IME first while composing).
- Factory paint colours: vehicles with colour variations show a swatch on the right of their row; open it to switch between the vehicle's own vanilla colours (original colours only, no custom paint mixing). Rail consists apply the same colour index to each car from that car's own factory palette, and choices save immediately for the next spawn. Fixed-livery vehicles show the dominant body-texture colour on their swatch.
- Click **Place**: a translucent preview plus heading arrow follows the cursor. Pointing at a road snaps to the driving-lane centre and aligns with the lane; pointing at terrain drops exactly on that ground point; water at any depth (shallow water, lakes/rivers above sea level, sampled over the whole footprint) and buildings turn red and refuse confirmation.
- `Q`/`E` rotate the heading (without rotating the vanilla camera), LMB confirms, `Esc` or right-click cancels; scroll/pan/rotate still work.
- Your car is never registered in the vanilla `VehicleManager`, takes no AI traffic slot and is never dispatched by the game.

</details>

<details>
<summary><b>🚆 Rail vehicles</b></summary>

- The `F9` garage adds a Rail filter covering the 11 rail vehicles actually loaded by the game: metro trains (01–04, including long and short variants), the intercity train, cargo trains (including 02) and the classic train; each train's full consist is pulled from the head prefab's vanilla trailer chain, so individual coaches and wagons never show up as separate garage entries.
- In placement mode the whole consist previews translucently snapped to the centreline of a matching track; `Q`/`E` turns it around, and a spot with no matching track nearby is refused with a notice.
- Rail vehicles follow the game's real track lane graph: at switches, crossings and parallel double tracks they choose the smoothest legal continuation instead of jumping between tracks. Every car in the consist rides one shared trail sampled by true arc length, so coaches hold steady spacing through junctions and curves without hitching or teleporting.
- `W`/`S` drive and brake, `Space` applies the handbrake, and the automatic gearbox plus `F10` speed/acceleration multipliers still apply. Rail stock stays on its rails, the city map only shows its position (road navigation is not available and the map says so), and the HUD shows a highlighted EMERGENCY BRAKE badge while the handbrake is held.

</details>

<details>
<summary><b>🎥 Ten camera views & feedback</b></summary>

- Cockpit / Hood / Bumper / Chase / Roof / Close Chase / Drone / Side / Wheel / Orbit, with a selectable default.
- Every exterior view clamps against terrain, road deck, kerbs, elevated ramps and bridges (with a boom sweep for orbiting views). The clamp is anchored to the road level the car is on, so driving under an interchange, overpass or footbridge never treats the overhead deck as ground and lifts the camera.
- Hold RMB or the arrow keys `←→↑↓` to look around (chase-family, drone, side and orbit shift position/height); release to recenter. Arrow-key look speed, recenter speed and the hold delay before recentering are adjustable (`F10` → Camera → Look-around; opening a panel also waits out the delay before recentering).
- Acceleration pitch, cornering roll, look-into-turn for chase cameras, road shake and speed-based FOV are included; street lights and other local lights stay stable at night.
- High-speed motion blur: enabled by default at 100% strength with a 200% cap; completely clean below 38% of stock top speed and fading in smoothly toward top speed. Active in all ten views with individually calibrated strength scaling. It follows the true camera-space direction of travel as a one-directional trail: forward driving streaks radially around the real vanishing point, while looking sideways becomes a coherent lateral trail. 24 samples are composited at full resolution, masked to the outer part of the screen with self-car protection and reduced sky smear, keeping the screen centre, cockpit and HUD sharp. Toggle and tune strength (0–200%) in `F10` → Camera.
- Exiting blends the camera over ~0.45 s while the car smoothly fades out. `F10` → Camera offers three exit modes: Restore original / Stay · Map camera (default; keeps the pre-drive map angle and zoom) / Stay · Driving-like.

</details>

<details>
<summary><b>🗺️ City map & navigation</b></summary>

- Press `N` for the city map: a 4096×4096 dark basemap rendered from the live city — real road network, water, land, building footprints, pedestrian paths and city boundary — in time-sliced steps, refreshed automatically as the city grows or changes. Building footprints are colour-coded by type — residential, commercial, industrial, office, public service, park and other — with a brighter palette, while decorative objects such as landscaping rocks are omitted, and every footprint keeps a uniform 2-physical-pixel inner outline at every zoom level. Roads are drawn as continuous chains with fills and fine deep ink-blue casings, with centrelines flattened adaptively from the original Bézier curves to sub-pixel tolerance so curved casings stay smooth instead of faceted; elevated roads, ramps and tunnels are layered by their clearance above terrain, steep slopes are split into height bands ordered along their length, and seams are patched only at real junctions and artificial splits so interchanges and overpasses stay legible. Road widths keep the three-tier hierarchy at a slimmer overall scale, and nearby non-adjacent parts of the same chain are split into separate draw passes to preserve the separator casing. During zoom and pan, vector building and road layers rebuild adaptively within a physical-pixel budget so distant blocks stay crisp instead of blurring.
- Click any road to pin a destination on the nearest lane. A* routing follows real lane directions — never down a one-way street the wrong way, and turns only where lanes actually connect. Unreachable destinations show a clear notice and retry automatically (rail vehicles show their position only and do not support road navigation).
- Map and minimap show the highlighted route, destination, turn arrow, remaining distance, ETA and an arrival notice; leaving the route by ~30 m reroutes automatically, and the already-driven part of the route is hidden.
- Smooth wheel zoom anchored under the cursor, middle-drag or WASD panning, left-click a road to set the destination, "Center car" / "Whole city" shortcuts, or right-click to clear the destination; cached vector layers are transformed while panning/zooming, and dragging, WASD panning or wheel zooming all keep streaming and rebuilding the building layer (during zoom it uses a lightweight half-resolution cache with throttled rebuilds to stay fluid, then swaps back to the full-resolution crisp layer once the glide settles). A fullscreen button in the map canvas's bottom-right corner expands the map edge-to-edge across the game view, hiding the sidebar and window chrome; click it again or press `Esc` to exit fullscreen first, then `Esc` again to close the map. Opening the map, garage or settings panel while driving pauses your own vehicle by default (position, speed, steering, suspension and wheel state freeze while the city keeps running; closing the panel resumes the exact state); in `F10` → Driving → Pause & Background you can turn vehicle pausing off and choose whether to pause the city simulation while a panel is open (off by default: time, traffic and citizens all freeze); with vehicle pausing off, automatic panel braking (on by default) and "also use the handbrake while panel-braking" (off by default: service brake alone is stable and will not slide) take over.
- Rounded-square bottom-left minimap: heading-up by default (switchable to fixed north-up), auto-zooming with speed (can be turned off) with adjustable size. It samples a complete map snapshot and keeps showing the previous complete map during a rebuild; traffic-light state changes no longer trigger full map rebuilds, and refreshes are throttled by a sub-pixel threshold so it follows smoothly at 300 km/h without blank patches.
- 3D road guide: a soft sky-blue ribbon follows the 3D centre line of the active driving lane, hugging ramps, slopes and elevated decks; sparse flowing light shuttles pass about every 22 m by default (they keep flowing forward at a steady pace relative to the car, speeding up in world space with vehicle speed; tails run roughly 13–18 m and lengthen further at speed with only the nose kept white-hot and the tail fading in route colour), and classic flowing chevrons can be selected instead (they also keep a steady relative flow pace at every speed); within ~30 m of the next turn the whole ribbon blends smoothly from sky blue to amber and returns to blue after the corner; a gentle pulsing halo with expanding ripples eases in about 100 m before the destination. The ribbon fades in from ~4 m ahead of the car and fades out at its far end, hiding while the map or a panel is open and fading out when off route.
- Destination and route persist between drives; both `F10`'s sixth tab "Navigation & Map" and the map's side panel toggle minimap, building-footprint and building-colour options; the guide has its own master switch plus separate toggles for flow markers, flowing light shuttles (off uses classic chevrons), the destination halo, a length slider (45–120 m) and a brightness slider (35–100%).

</details>

<details>
<summary><b>🎨 Interface, keys & settings</b></summary>

- Every screen rebuilt: `F9` garage, `F10` settings, driving HUD, placement card, toasts and the idle entry button — charcoal-blue translucent panels with vanilla steel-blue / sky-blue accents and soft shadows; settings use a vertical icon rail plus a content card, the garage adds colour-coded class badges and a Driving Settings shortcut button, and the settings footer offers a Vehicle Garage shortcut; sliders, toggles, keycaps and value pills are custom rounded controls. Switching between the garage and settings keeps the shared shell and backdrop in place: the outgoing page fades downward while the incoming page settles in from above, with the panel height easing smoothly between pages. Slider value fields use a crisp 1px cyan outline over a light chip, with a soft fade between rest and edit and aligned digits and units.
- The idle entry button defaults to the right-hand native mod button column below `Esc`, automatically avoiding buttons already there, and can be dragged freely with its position remembered. With "Fold launcher button into the Unified UI panel" enabled, it registers into the UUI panel when UnifiedUILib is present and collapses with the panel; otherwise it falls back to the standalone button automatically. Toggling applies live.
- Every driving key is rebindable on `F10` → Keys with conflict detection (names the owner and rejects) and one-click defaults; each changed key also gets its own circular-arrow reset icon that restores only that binding (a default key held by another action swaps automatically with a toast); XInput gamepad auto-detection works alongside keyboard and mouse.
- `Esc` always peels one layer: cancel rebinding → close the open panel/map → exit driving — it never drags the vanilla pause menu along. `F7` still opens the vanilla Debug Output window.
- `F10` has six pages: Driving, Physics & Grip, Camera, Keys, General & Collision, Navigation & Map. Changes apply live and auto-save to `CityHorizon.xml`; every slider, toggle, segmented choice and key that differs from its default fades in a circular-arrow reset button at the end of its row, restoring only that item; "Reset to defaults" still asks for confirmation; while a panel is open the mouse wheel only scrolls its list and never zooms the camera behind it. Row reset buttons use a continuous circular-arrow icon with no backing box — translucent at rest and smoothly solid on hover — and tab underlines glide on a critically damped spring.
- Top-speed scale defaults to 1.0× (about 160 km/h for sedans, 90 km/h for buses, 85 km/h for trucks) and is adjustable from 0.4× to 4×.
- `F10` → Physics & Grip adds two live-tuning sections, **Heavy Vehicles** and **Rail & Emergency Vehicles**, with 11 sliders: heavy CG height (80–120%), heavy lateral stability cap (50–90%), anti-roll bar strength (0.45–1.20×), roll damping (1.35–3.50), truck power (60–160%), bus power (70–150%), rail top speed (50–150%), rail emergency brake (1.20–3.00×), fire truck top speed (85–140 km/h), ambulance top speed (125–180 km/h) and police car top speed (160–240 km/h). Defaults match 0.12.5 exactly; the global speed and acceleration scales still stack.

</details>

<details>
<summary><b>💥 Collision & simulation isolation</b></summary>

- Collision is ON by default (`X` toggles the master switch): buildings, vehicles and pedestrians each have an independent toggle, and by default only buildings block the car (vehicles and pedestrians are OFF unless enabled in settings).
- Collision is purely geometric — it never pushes, damages or reroutes any AI vehicle or pedestrian, and never triggers complaints, deaths or logistics changes. Vanilla AI cannot see your car, so an AI vehicle approaching from behind passes through you.

</details>

## ❓ FAQ

- **What does `F7` do?** It still opens the vanilla Debug Output window. Mod defaults avoid `F1` / `F5` / `F7` / `F12`.
- **Can `Esc` close several layers at once?** No: cancel rebind → close the current panel or map → exit driving, one layer per press. While the map is open, `Esc` closes only the map.
- **Does it conflict with FPSCamera / Cinematic Camera Extended / IOperateIt?** FPSCamera coexists; exiting fully restores the vanilla camera, FOV, shadows and UI. Cinematic Camera Extended's UI hotkey (default `C`) is temporarily suspended while driving and restored on exit. Disable the driving feature of IOperateIt and similar mods first.
- **Why isn't it on Steam Workshop?** Not uploaded yet — install manually as above.
- **Do the mouse wheel, WASD or middle-drag leak to the camera when a panel or the map is open?** No: the wheel only scrolls a panel and only zooms the map inside the map; WASD only pans the map and middle-drag only pans it, while the settings and garage panels also suppress the vanilla camera's wheel, keyboard and middle-drag rotation input.
- **Known limitations**: passenger cars share the same hand-built, detailed cockpit (dual analogue gauges, centre digital display, centre screen and rear-view mirror), scaled to fit body size, while buses, trucks and rail stock use a simplified cab; rail vehicles stay on their rails and do not support road navigation; collision blocks but never pushes; steering-wheel peripherals are not supported; articulated road vehicles, ships and planes are not supported yet.

## 🛠 Building from source

Requires the .NET SDK (the project targets `net35` using reference assemblies from NuGet).

```powershell
dotnet build src/CityHorizon/CityHorizon.csproj -c Release
```

The default game directory is `E:\SteamLibrary\steamapps\common\Cities_Skylines`; change `<GameDir>` in `CityHorizon.csproj` if yours differs. Build output goes to `artifacts/` and is also copied into your local Mods folder (remove the `DeployArtifacts` target in the csproj to turn that off).

## 🙏 Credits & license

- The camera takeover/restore approach was inspired by the MIT-licensed **FPSCamera** project and its contributors; City Horizon's driving camera, physics, cockpit, navigation and UI are original implementations.
- Navigation icons use the official **Material Symbols Rounded** icon set by Google (Apache 2.0); see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Thanks to everyone who plays and gives feedback.

MIT © 2026 Xi-mizuiro — see [LICENSE](LICENSE).