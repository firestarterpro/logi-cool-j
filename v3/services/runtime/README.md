# Runtime

Shared local runtime for Action Library entries, recipes, context resolution, staged execution, result capture, hardware projection, provider routing, privacy and diagnostics. Workspace, completion events and transforms plug in through `BuiltinRegistry` and `HardwareProjection.RegisterDynamicView`.

Basic operation stays useful offline and without AI inference. The assembly has no network references.

- `LogiCoolJ.Runtime` the library (composition: `LogiRuntime`). Data root `%LOCALAPPDATA%\LogiCoolJ\` or `LOGICOOLJ_HOME`.
- `LogiCoolJ.Runtime.Tests` xUnit, synthetic data only, temp data roots under `%TEMP%\logicoolj-tests`.
