# UI Primitives

Reusable Dashboard primitives that contain no owner-specific data.

- `src/api-types.ts` hand-written TypeScript mirror of the Dashboard API DTOs (C# source: `v3/apps/host/LogiCoolJ.Host/Api/Dtos.cs` and the Contracts records). Keep both in step.
- `src/tokens.css` shared light/dark design tokens.
- `src/format.ts` pure formatting helpers.

Keep visual components separate from provider authority, runtime execution, and private configuration. Hardware projections remain readable, stateful, and recoverable rather than reproducing full desktop interfaces.
