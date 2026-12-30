namespace OneClash.Engine;

// Link an action to a single observed session. The row index and current
// filter play no part in a close request, even after a reload or a reconnect.
internal sealed record FlowTarget(IEngineSession Session,string? Owner,Flow? Item)
{
    internal static bool Same(Flow a,Flow b)=>
        !string.IsNullOrWhiteSpace(a.Id)&&a.Id is not ("." or "..")&&a.Id==b.Id&&a.Start==b.Start&&a.Network==b.Network&&
        a.Host==b.Host&&a.Port==b.Port&&a.Ip==b.Ip&&a.Application==b.Application;
    internal bool Current(Client client)=>ReferenceEquals(Session,client.Runtime)&&Owner==client.Active?.Id&&client.Connected;
}

internal sealed partial class Client
{
    internal Traffic? FlowDetails {get;private set;}
    internal DateTimeOffset? FlowTime {get;private set;}
    internal bool TrafficReadFailed {get;private set;}

    internal async Task CloseFlow(FlowTarget target,CancellationToken token=default)
    {
        await Exclusive(async ct=>
        {
            void Verify()
            {
                if(!target.Current(this)||StopRequested)
                    throw new UserError("连接会话已更换，本次没有关闭任何请求。请刷新后重试。");
            }
            Verify();
            if(target.Item is {} item)
            {
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(5));
                var snapshot=await target.Session.Stats(true,limit.Token);
                Verify();
                var candidates=snapshot.Flows.Where(f=>f.Id==item.Id).Take(2).ToArray();
                if(candidates.Length!=1||!FlowTarget.Same(item,candidates[0]))
                    throw new UserError("原连接已结束或身份发生变化。请刷新列表。");
            }
            await target.Session.Drop(target.Item?.Id,ct);
        },token);
        await Poll(true);
    }
}
