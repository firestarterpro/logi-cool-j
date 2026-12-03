# Local Profile Example

`profile/*.json` is a complete synthetic profile (fake projects under `C:\Example`, fake routines). It loads with zero issues and doubles as the test fixture. `routines/project-status.ps1` is a harmless sample script.

A real profile lives outside the public Git checkout and is read from `%LOCALAPPDATA%\LogiCoolJ\profile`. Secrets stay in the credential authority and are never copied into the profile.

Files: library.actions.json, library.recipes.json, bindings.json, routines.json, projects.json, providers.json, hardware.json, privacy.json, settings.json (execution expiry, timeout and output limits).
