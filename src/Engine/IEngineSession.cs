namespace OneClash.Engine;

internal interface IEngineSession : IAsyncDisposable
{
    Catalog Catalog { get; }
    int ProcessId { get; }
    bool Alive { get; }
    bool Probe { get; }
    event Action<IEngineSession>? Exited;
    Task Reload(Profile profile,Preferences settings,CancellationToken ct);
    Task ChangeMode(Routing mode,CancellationToken ct);
    void ValidateSelection(string group,string name){}
    Task Select(string group,string name,CancellationToken ct);
    Task Drop(string? id,CancellationToken ct);
    Task RefreshProvider(string name,bool rules,CancellationToken ct);
    Task Flush(bool fake,CancellationToken ct);
    Task UpdateGeo(CancellationToken ct);
    Task<string[]> Resolve(string host,CancellationToken ct,bool ipv6=false);
    Task<Catalog> Nodes(CancellationToken ct);
    Task<Catalog> Observe(CancellationToken ct)=>Nodes(ct);
    bool CompactDirectory=>false;
    Task<Traffic> Stats(bool details,CancellationToken ct);
    Task<bool> Healthy(int port,CancellationToken ct);
}
