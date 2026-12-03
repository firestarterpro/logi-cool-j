# Logi Cool J — Phase 3 Capability Discovery Report (Reconciled)

**Date:** 2026-12-03  
**Repository:** `C:\Templar Archives\Forge\Logi.Cool.J` (`master`)  
**Status:** Phase 3 discovery complete and reconciled; stopped before Phase 4.

---

## 1. Provenance & Environments

| Run | Options+ | Logi Plugin Service / `PluginApi.dll` | `v2` Compile Target |
|---|---|---|---|
| **Codex Discovery (2026-12-02)** | `2.9.1013853` | `6.4.2.3414` (self-contained `.NET 10` runtime) | `.NET 8` / `LogiPluginTool 6.1.4.22672` |
| **Post-Update Verification (2026-12-03)** | `3.0.1033034` | `6.4.3.3655` | `.NET 8` / `PluginApi 6.1.4` |

**Recovered Codex Artifacts (external to this repo):**
- `C:\Users\kcorn\Documents\Codex\2026-12-02\new-chat-2\work\phase3-discovery\v3\docs\CAPABILITY_DISCOVERY_REPORT.md`
- `C:\Users\kcorn\Documents\Codex\2026-12-02\new-chat-2\work\phase3-discovery\v3\experiments\Measure-InstalledPluginApi.ps1`

---

## 2. Owner-Verified Hardware & Service Behavior

- **Connectivity:** Keypad connected via USB/HID (`046D:C354`); Dialpad connected as its own Bluetooth device in Windows.
- **Native Rotary Scroll *(supersedes Codex's earlier note)*:** Codex's `2026-12-02` note that turning both rotary controls produced "no noticeable result" is **superseded** by the owner's follow-up confirming both the dial and roller scrolled normally with their existing Options+ assignments, and by the `2026-12-03` physical `DialProbeAdjustment` SDK test.
- **Keypad Paging:** Holding a Keypad paging key did nothing special; paging occurred normally on release and stopped at the end rather than wrapping.
- **Recovery:** Restarting `Logi Plugin Service` and Windows sleep/wake both recovered quickly.

---

## 3. Verified `DialProbeAdjustment` Callback Results (`3.0.1033034` / `6.4.3.3655`)

`DialProbeAdjustment` ([DialProbeAdjustment.cs](file:///C:/Templar%20Archives/Forge/Logi.Cool.J/v2/src/LogiCoolJPlugin/Actions/DialProbeAdjustment.cs)) is preserved in `v2` as an **explicitly diagnostic fixture** (`Probes → Dial Probe`).

- **Test:** Bound a Dialpad rotary slot to `Dial Probe` in Options+ after the `6.4.3.3655` update and turned the dial.
- **Result:** `LogiCoolJ.log` recorded live `[DialProbe] ApplyAdjustment` callbacks in real time with signed `diff` values (`diff=-7` through `diff=+11`, tracking `value` from `-98` to `3`).
- **Conclusion:** Physical Dialpad SDK callback delivery (`PluginDynamicAdjustment.ApplyAdjustment`) is verified working under `Logi Plugin Service 6.4.3.3655`.

---

## 4. Offline SDK Findings (Codex `Measure-InstalledPluginApi.ps1` on `6.4.2.3414`)

- **Signed-magnitude adjustment dispatch:** In-process `TryApplyAdjustment("", diff)` with `+1, -2, +9, -10` delivered each original delta to `ApplyAdjustment` and returned clamped indices `3, 1, 4, 0` (range `0–4`, starting at `2`). `TryRunCommand("")` reset to `2`.
- **Dynamic artwork measurements:** Using `BitmapBuilder`, `Clear(BitmapColor)`, `DrawText`, and `ToArray(Png)` for `READY`, `STALE`, and `OFFLINE` states produced **9 distinct in-memory PNGs** (distinct SHA-256 hashes) at SDK canvas sizes:
  - `Width60` → `50×50`
  - `Width90` → `80×80`
  - `Width116` → `116×116`
- **Dynamic folders & raw-slot multi-key rendering:**
  - `PluginDynamicFolder` exposes `Close()`, closes on Back / workspace / page / foreground-app changes, and provides `ProcessButtonEvent` / `ProcessButtonEvent2`, `ProcessEncoderEvent`, `ProcessTouchEvent`, and `CommandImageChanged`.
  - Logitech's 3×3 `SnakePlugin` demonstrates coordinated nine-image snapshot rendering and per-tile invalidation using raw slot keys.

---

## 5. Layer Separation (Do Not Conflate)

| Layer | Capabilities |
|---|---|
| **Options+ (Host App)** | Device-specific profiles (foreground-app follow), Actions Ring (8-item overlay), Smart Actions, icon editing, built-in dial/roller speed/direction & directional shortcuts, native contextual dial. |
| **Logitech Plugin SDK (`PluginApi`)** | `PluginDynamicCommand` (`GetCommandDisplayName`, `GetCommandImage`, `ActionImageChanged`), multistate actions (`SetCurrentState`), `PluginDynamicAdjustment` (`ApplyAdjustment(string, int)`, reset), `PluginDynamicFolder` (raw-slot rendering, `Close()`), native keyboard/mouse/clipboard helpers. |
| **Logi Cool J (Our Repo)** | **Track A:** Browser builder (`logi-cool-j-builder.html`) + `yaml2lp5.py` generating `.lp5` profiles.<br>**Track B:** `v2` `.NET 8` plugin watching `keys.yaml` to redraw live labels, persist virtual page, keep last-good layout on bad YAML, and run key/launch/text/page steps. |

---

## 6. Architecture & Design Leads for Phase 4

- **Two-axis physical browser:** Turn the dial to scrub recent projects, items, or snapshots; use the roller for a second axis (time range or browse scope); render selected item + age; use an explicit nearby button to open/confirm.
- **Stale-selection protection:** Keep action identity and authorization at the provider boundary; model readiness and observed state separately; carry surface compatibility, observed timestamp, and fallback route into the projection. Rotary callbacks only change a staged selection or bounded reversible value; a separate explicit action commits approved work.
- **Externally sourced leads (unverified locally):** Perplexity research and Logitech's public `DemoPlugin`, `HapticsPlugin`, and `SnakePlugin` examples.
- **Dropped for this phase:** Direct HID control, animation-led UI, Console haptics (SDK documents MX Master 4 as the only haptics receiver), touch gestures, long press, and large-dial center click.
- **Limitations:** `keys.yaml` `FileSystemWatcher` reloads silently without `INFO` log entries; `6.4.3.3655` `PluginApi.dll` reflection from PowerShell hits `ReflectionTypeLoadException` without sibling assemblies.
