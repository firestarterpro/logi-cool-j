// Hand-written mirror of the C# Dashboard API DTOs (v3/apps/host/LogiCoolJ.Host/Api/Dtos.cs and the Contracts records).
// camelCase JSON; enums are camelCase strings. Keep in step with the C# side.

export type LiveState = 'idle' | 'current' | 'stale' | 'offline' | 'waiting' | 'running' | 'completed' | 'failed' | 'needsReview' | 'needsInput' | 'armed';
export type SlotRole = 'pinned' | 'suggestion' | 'workspace' | 'empty';
export type StagingState = 'draft' | 'staged' | 'approved' | 'running' | 'succeeded' | 'failed' | 'cancelled' | 'expired' | 'invalidated';
export type InvocationOutcome = 'done' | 'staged' | 'needsReview' | 'blocked' | 'failed' | 'unavailable';
export type Confidence = 'unknown' | 'guessed' | 'verified' | 'explicit';
export type Availability = 'available' | 'degraded' | 'unavailable' | 'unknown';

export interface WindowRef { hwnd: number; processId: number; processName: string; title: string; observedAt: string }
export interface ReturnTarget { window: WindowRef | null; sourceKind: string | null; conversationRef: string | null; confidence: Confidence }
export interface StagedCommand { text: string; shell: string; shellReason: string | null; workingDirectory: string | null; projectId: string | null; returnTarget: ReturnTarget }
export interface Blocker { code: string; message: string }
export interface StagingTransaction {
  transactionId: string; revision: number; origin: string; command: StagedCommand; fingerprint: string; state: StagingState;
  blockers: Blocker[]; classificationNotes: string[]; contextSnapshotId: string | null; createdAt: string; updatedAt: string; expiresAt: string;
}
export interface ResultCapture {
  transactionId: string; exitCode: number | null; timedOut: boolean; cancelled: boolean; stdoutPreview: string; stderrPreview: string;
  truncated: boolean; totalOutputBytes: number; duration: string; finishedAt: string; fullOutputPath: string | null;
}
export interface PrivacyView { sensitivity: string; route: string; findingKinds: string[]; reason: string }
export interface StagingView {
  transaction: StagingTransaction; hasGrant: boolean; grantExpiresAt: string | null; result: ResultCapture | null; resultText: string | null;
  privacy: PrivacyView; returnTargetVerified: boolean | null; summary: string;
}
export interface InvocationResult { actionId: string; outcome: InvocationOutcome; message: string; transactionId: string | null; resultRef: string | null }
export interface InvokeResponse { result: InvocationResult; staging: StagingView | null }

export interface Device { deviceId: string; kind: string; name: string; state: string; batteryPercent: number | null; charging: boolean | null; detail: string | null; observedAt: string }
export interface Provider { providerId: string; name: string; kind: string; availability: Availability; lastObservedAt: string | null; detail: string | null; source: string | null }
export interface ProfileIssue { file: string; severity: 'info' | 'warning' | 'error'; message: string; location: string | null }
export interface AppState {
  version: string; hardwareMode: string; logitechProcesses: string[]; canTakeOver: boolean; dataRoot: string; offline: boolean; networkPolicy: string;
  devices: Device[]; providers: Provider[];
  privacy: { outboundEnabled: boolean; defaultRoute: string; confidentialPatterns: number; statement: string };
  counts: { actions: number; recipes: number; bindings: number; routines: number; projects: number; providers: number };
  profile: { errors: number; warnings: number; loadedAt: string; issues: ProfileIssue[] };
  stagingActive: number; stagingNeedsReview: number; hardwareView: string; viewStack: string[];
  dataRootInfo?: { root: string; virtualized: boolean; packageFullName: string | null; completionInboxes: string[]; mirrorInboxes: string[]; warning: string | null };
  hardwareReleased?: boolean;
}

export interface Evidence { projectId: string; path: string; locator: string; type: string }
export interface DisplayHints { icon: string | null; colorToken: string | null; label: string | null; badge: string | null; liveStateMapping: string | null }
export interface LibraryAction {
  id: string; name: string; description: string; category: string; secondaryCategories: string[]; providerId: string; ownerProjectId: string | null;
  inputs: string[]; output: string | null; risk: string; riskDetails: string | null; confirmation: string; surfaces: string[]; contexts: string[];
  composable: boolean; readiness: string; evidence: Evidence[]; display: DisplayHints | null;
}
export interface RecipeStep { step: number; instruction: string; capabilityRefs: string[]; mode: string; dependsOn: number[] | null }
export interface LibraryRecipe {
  id: string; name: string; description: string; category: string; providerId: string; risk: string; confirmation: string; readiness: string;
  deterministicSteps: RecipeStep[]; aiSteps: string[]; approvalBoundaries: string | null; failureBehavior: string | null;
}
export interface ActionBinding { actionId: string; kind: string; parameters: Record<string, string> }
export interface RoutineParameter { name: string; type: string; allowedValues: string[] | null; pattern: string | null }
export interface Routine { id: string; name: string; shell: string; scriptName: string; scriptSha256Prefix: string; parameters: RoutineParameter[]; timeoutSeconds: number }
export interface SlotAssignment { tileIndex: number; role: SlotRole; actionId: string | null; label: string | null; icon: string | null; state: LiveState; badge: string | null }
export interface SurfaceView { viewId: string; title: string; slots: SlotAssignment[]; temporary: boolean }
export interface HardwareProfile { homeViewId: string; views: SurfaceView[]; dialpad: { dialAction: string | null; rollerAction: string | null; buttonActions: (string | null)[] }; brightness: number; edgeGlowEnabled: boolean }
export interface Library { actions: LibraryAction[]; recipes: LibraryRecipe[]; bindings: ActionBinding[]; routines: Routine[]; hardware: HardwareProfile; navActions: string[] }

export interface Project { id: string; name: string; rootPath: string | null; defaultShell: string | null }
export interface WindowInfo { hwnd: number; processId: number; processName: string; title: string }

export interface HardwareTile { index: number; actionId: string | null; label: string | null; icon: string | null; role: SlotRole; state: LiveState; badge: string | null; png: string }
export interface HardwareState {
  hardwareMode: string; devices: Device[]; viewId: string; title: string; stack: string[]; selectedTile: number | null; scope: 'tiles' | 'views';
  tileWidth: number; tileHeight: number; tiles: HardwareTile[]; simulatorControls: boolean;
}

export interface DiagnosticEvent { eventId: string; at: string; level: 'info' | 'warning' | 'error'; component: string; code: string; message: string; recoveryActionId: string | null }
export interface RecoveryAction { id: string; title: string; description: string }
export interface Diagnostics { events: DiagnosticEvent[]; recovery: RecoveryAction[]; profileIssues: ProfileIssue[] }

export interface WsEvent { type: string; at: string; payload: unknown }
export interface ApiError { code: string; message: string }

export type CompletionKind = 'completed' | 'failed' | 'needsInput' | 'stale' | 'unavailable';
export interface CompletionEvent {
  eventId: string; sourceTool: string; kind: CompletionKind; dedupeKey: string; sessionId: string | null; projectId: string | null;
  workingDirectory: string | null; summary: string | null; window: WindowRef | null; occurredAt: string; receivedAt: string;
}
export interface CompletionItem { event: CompletionEvent; ageSeconds: number; stale: boolean; windowVerified: boolean; projectName: string | null }
export interface CompletionSourceHealth { sourceTool: string; available: boolean; lastObservedAt: string | null; detail: string | null }
export interface CompletionState { items: CompletionItem[]; sources: CompletionSourceHealth[] }

export type WorkspaceItemKind = 'projectFolder' | 'file' | 'terminal' | 'conversation' | 'tool' | 'url';
export type WorkspaceItemOutcome = 'pending' | 'reused' | 'opened' | 'missing' | 'failed' | 'skipped';
export interface WorkspaceItem { itemId: string; kind: WorkspaceItemKind; label: string; target: string; required: boolean; order: number }
export interface WorkspaceItemResult { itemId: string; outcome: WorkspaceItemOutcome; window: WindowRef | null; detail: string | null; elapsed: string }
export interface WorkspaceReport { workspaceId: string; projectId: string; items: WorkspaceItemResult[]; complete: boolean; finishedAt: string }
export interface WorkspaceInfo { workspaceId: string; projectId: string; projectName: string | null; items: WorkspaceItem[]; report: WorkspaceReport | null }

export interface TransformTemplate { templateId: string; name: string; description: string; engine: 'deterministic' | 'localAi' | 'cloudAi'; actionId: string | null }
export interface TransformResult {
  requestId: string; templateId: string; originalText: string; outputText: string; engine: string; route: string; routeLabel: string; notes: string[]; createdAt: string;
}
export interface ForgeState { templates: TransformTemplate[]; current: TransformResult | null; history: TransformResult[] }
