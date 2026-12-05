# Local Profile Example

`profile/*.json` is a complete synthetic profile (fake projects under `C:\Example`, fake routines). It loads with zero issues and doubles as the test fixture. `routines/project-status.ps1` is a harmless sample script.

A real profile lives outside the public Git checkout and is read from `%LOCALAPPDATA%\LogiCoolJ\profile`. Secrets stay in the credential authority and are never copied into the profile.

hardware.json settings: `brightness` (0-100, default 80), `edgeGlowEnabled` (default true), `motionPreference` ("full", "reduced" or "static"; default "static"). motionPreference is read and validated but not used in v1; it is reserved for tile motion later. A missing brightness or edgeGlowEnabled takes its default instead of 0/false.

Files: library.actions.json, library.recipes.json, bindings.json, routines.json, projects.json, providers.json, hardware.json, privacy.json, settings.json (execution expiry, timeout and output limits).

The example `tools` view has a Dictate tile (`high-templar.show`) that opens the synthetic High Templar page; it shows unavailable until a transport is configured.
