using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace OneClash.Engine;

internal readonly record struct DelayReading(int Value,DateTimeOffset? At,bool Changed=false)
{
    static readonly TimeSpan Lifetime=TimeSpan.FromMinutes(15);
    internal bool Historical(bool connected,DateTimeOffset now)=>Changed||!connected||At is not {} time||
        now<time||now-time>=Lifetime;
    internal int Rank(bool connected,DateTimeOffset now)=>Value>0&&!Historical(connected,now)?Value:int.MaxValue;
    internal DateTimeOffset NextChange(DateTimeOffset now)
    {
        if(Changed||Value<=0||At is not {} time)return DateTimeOffset.MaxValue;
        if(now<time)return time;
        return now-time<Lifetime?time+Lifetime:DateTimeOffset.MaxValue;
    }
}

internal sealed partial class Client
{
    // Keep only the latest result for the same member. History must never be
    // used to sort the live table or to fill a hole in a new batch.
    internal int DelayRevision {get;private set;}
    readonly Dictionary<string,DelayReading> _previousDelays=new(StringComparer.Ordinal);
    internal DelayReading? PreviousDelay(string? name)
    {
        if(name==null)return null;
        lock(_samples)
        {
            if(Latencies.TryGetValue(name,out var value))
                return new(value,_delayTimes.TryGetValue(name,out var stamp)?stamp:null);
            return _previousDelays.TryGetValue(name,out var old)?old:null;
        }
    }

    // Compare local interface/gateway/address sets in this process only. The
    // actual addresses never go to the log, a report or the user profile.
    static int? PhysicalPath()
    {
        try
        {
            var hash=new HashCode();
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces().OrderBy(n=>n.Id,StringComparer.Ordinal))
            {
                if(nic.OperationalStatus!=OperationalStatus.Up||nic.NetworkInterfaceType==NetworkInterfaceType.Loopback||
                    TunHealth.Candidate(nic.Name))continue;
                var props=nic.GetIPProperties();
                if(props.GatewayAddresses.Count==0)continue;
                hash.Add(nic.Id);
                foreach(int gateway in props.GatewayAddresses.Select(g=>g.Address.GetHashCode()).Order())hash.Add(gateway);
                foreach(int ip in props.UnicastAddresses.Select(a=>a.Address)
                    .Where(a=>!a.IsIPv6LinkLocal).Select(a=>a.GetHashCode()).Order())hash.Add(ip);
            }
            return hash.ToHashCode();
        }
        catch(Exception e) when(e is NetworkInformationException or InvalidOperationException or
            NotSupportedException or System.Security.SecurityException or SocketException){return null;}
    }
    int? _baseline;
    long _watchAt,_sequence;
    internal Func<int?>? SimulatedNetwork {get;set;}
    internal async Task CheckMeasurementPath(CancellationTokenSource? starting=null,bool force=false)
    {
        long sequence;
        CancellationTokenSource? current;
        lock(_samples)
        {
            if(_stopping||starting!=null&&_test!=starting)return;
            long now=Environment.TickCount64;
            if(starting==null&&!force&&(now<_watchAt||!Testing&&Latencies.Count==0&&_rates.Count==0&&
                LastMeasurement is not {Historical:false}))return;
            _watchAt=now+(Testing?850:15000);
            sequence=++_sequence;
            current=_test;
        }
        int? next=_sandbox&&SimulatedNetwork!=null?SimulatedNetwork():await Task.Run(PhysicalPath);
        if(next==null)return;
        bool interrupt=false;
        lock(_samples)
        {
            if(_sequence!=sequence||_stopping||current!=_test)return;
            var before=_baseline;_baseline=next;
            if(before==null||before==next)return;
            foreach(var (name,ms) in Latencies)
                _previousDelays[name]=new(ms,_delayTimes.TryGetValue(name,out var stamp)?stamp:null,true);
            Latencies.Clear();_delayTimes.Clear();_rates.Clear();_rateContext=null;DelayRevision++;
            MarkReportsHistorical();
            if(current!=null&&starting==null)
            {
                MeasurementRevision++;
                interrupt=true;
            }
        }
        if(interrupt)CancelTests(current,"网络路径已变化");
        Changed?.Invoke();
    }
}
