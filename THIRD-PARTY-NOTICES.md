# Third-party notices

City Horizon bundles pre-rasterised icons from the following open-source icon set:

## Material Symbols Rounded

- Source: Google Material Symbols (https://fonts.google.com/icons)
- Copyright: Google LLC and Material Design contributors
- License: Apache License 2.0 (https://www.apache.org/licenses/LICENSE-2.0)
- Files: `src/CityHorizon/Assets/NavIcons/*.png` (rasterised from the official `materialsymbolsrounded` SVGs; icons used: `straight`, `turn_slight_left`, `turn_slight_right`, `turn_left`, `turn_right`, `turn_sharp_left`, `turn_sharp_right`, `u_turn_left`, `where_to_vote`, `location_on`, `navigation`, `explore`) and `src/CityHorizon/Assets/UiIcons/cityhorizon_reset_80.png` (`restart_alt`).
- Modifications: cropped to a square, converted to white alpha masks and embedded as PNG resources; tinting and layout are handled by City Horizon at runtime.

Licensed under the Apache License, Version 2.0. You may obtain a copy of the License at
https://www.apache.org/licenses/LICENSE-2.0

## Tunnel View (adapted)

- Source: https://github.com/wayne0926/cities-skylines-mods (`TunnelView/Core.cs`)
- Copyright: Copyright (c) 2026 wayne0926
- License: MIT License
- Files: adapted in `src/CityHorizon/Core/TunnelInterior.cs` (runtime tunnel shell/floor mesh generation, lining texture, tunnel lamp rendering).
- Modifications: reworked for City Horizon without Harmony; per-family portal-visibility reveal (tunnel interiors visible from outside near a tunnel entrance); material tinting when viewed from outside; traffic/underground-vehicle handling through camera layer masks and temporary material swaps instead of RenderInstance patches; generated meshes are excluded from City Horizon's road-surface sampling; camera-controller override and settings removed.

MIT License

Copyright (c) 2026 wayne0926

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.