using System.Net.Sockets;

namespace OneClash.Engine;

// Only establish TCP to the endpoint selected by SocketsHttpHandler. For a
// proxied request this is the proxy, not the destination in the subscription.
// The handler still owns HTTP, redirects, CONNECT, SNI and TLS verification.
internal static class ControlConnection
{
    internal static async ValueTask<Stream> Open(SocketsHttpConnectionContext context,CancellationToken ct)
    {
        var peer=context.DnsEndPoint;
        if(IPAddress.TryParse(peer.Host,out var ip))
            return await Dial([ip],peer.Port,ct).ConfigureAwait(false);

        Task<IPAddress[]> Lookup(AddressFamily family,CancellationToken token)=>
            Dns.GetHostAddressesAsync(peer.Host,family,token);

        var family=peer.AddressFamily;
        if(family==AddressFamily.Unspecified)
        {
            if(!Socket.OSSupportsIPv6)family=AddressFamily.InterNetwork;
            else if(!Socket.OSSupportsIPv4)family=AddressFamily.InterNetworkV6;
        }
        if(family!=AddressFamily.Unspecified)
        {
            var addresses=await Lookup(family,ct).ConfigureAwait(false);
            return await Dial(addresses,peer.Port,ct).ConfigureAwait(false);
        }
        return await Race(Lookup,(addresses,token)=>Dial(addresses,peer.Port,token),ct).ConfigureAwait(false);
    }

    static async Task<Stream> Dial(IPAddress[] addresses,int port,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(addresses.Length==0)throw new SocketException((int)SocketError.HostNotFound);
        var socket=new Socket(addresses[0].AddressFamily,SocketType.Stream,ProtocolType.Tcp);
        try
        {
            socket.NoDelay=true;
            await socket.ConnectAsync(addresses,port,ct).ConfigureAwait(false);
            return new NetworkStream(socket,ownsSocket:true);
        }
        catch{socket.Dispose();throw;}
    }

    // A pending AAAA response can delay the combined Windows lookup by
    // several seconds even with an available A answer. Use the OS resolver
    // for both families and preserve its ordering within each family.
    internal static async Task<Stream> Race(
        Func<AddressFamily,CancellationToken,Task<IPAddress[]>> lookup,
        Func<IPAddress[],CancellationToken,Task<Stream>> dial,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token=stop.Token;
        var aaaa=Resolve(AddressFamily.InterNetworkV6);
        var v6=Start6();
        var v4=Start4();
        Task<Stream?>? keep=null;
        try
        {
            var first=await Task.WhenAny(v6,v4).WaitAsync(ct).ConfigureAwait(false);
            var other=first==v6?v4:v6;
            var choice=first.IsCompletedSuccessfully&&first.Result!=null?first:other;
            var stream=await choice.WaitAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            keep=choice;
            return stream!;
        }
        finally
        {
            stop.Cancel();
            if(v6!=keep)_=Discard(v6);
            if(v4!=keep)_=Discard(v4);
        }

        async Task<IPAddress[]> Resolve(AddressFamily family)
        {
            var addresses=await lookup(family,token).ConfigureAwait(false);
            if(addresses.Length==0)throw new SocketException((int)SocketError.HostNotFound);
            return addresses;
        }
        async Task<Stream?> Start6()
        {
            var addresses=await aaaa.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return await dial(addresses,token).ConfigureAwait(false);
        }
        async Task<Stream?> Start4()
        {
            if(v6.IsCompletedSuccessfully)return null;
            var addresses=await Resolve(AddressFamily.InterNetwork).ConfigureAwait(false);
            // RFC 8305 resolution and connection delays. A rejected IPv6
            // connection wakes the fallback immediately. No HTTP is duplicated.
            if(!aaaa.IsCompleted)await Task.WhenAny(aaaa,Task.Delay(50,token)).ConfigureAwait(false);
            if(aaaa.IsCompletedSuccessfully&&!v6.IsCompleted)
                await Task.WhenAny(v6,Task.Delay(250,token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(v6.IsCompletedSuccessfully)return null;
            return await dial(addresses,token).ConfigureAwait(false);
        }
    }

    static async Task Discard(Task<Stream?> other)
    {
        // A losing attempt can still hand us a connected socket after cancel.
        try{(await other.ConfigureAwait(false))?.Dispose();}
        catch(Exception e) when(e is not OutOfMemoryException){}
    }
}
