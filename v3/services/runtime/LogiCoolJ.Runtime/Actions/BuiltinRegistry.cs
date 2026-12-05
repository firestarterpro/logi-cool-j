using LogiCoolJ.Contracts.Runtime;

namespace LogiCoolJ.Runtime.Actions;

public delegate Task<InvocationResult> BuiltinHandler(InvocationRequest request, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken);

/// <summary>Plug-in point for runtime built-ins (MasterShell now; workspace.open, catcher.return, forge.transform later).</summary>
public sealed class BuiltinRegistry
{
    private readonly Dictionary<string, BuiltinHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);
    public void Register(string id, BuiltinHandler handler) => _handlers[id] = handler;
    public bool TryGet(string id, out BuiltinHandler handler) => _handlers.TryGetValue(id, out handler!);
    public IReadOnlyCollection<string> Ids => _handlers.Keys;
}
