#if !ONECLASH_TUNNEL
using System.Net.Http.Json;

namespace OneClash.Engine;

internal sealed partial class CoreSession
{
    internal async Task<BenchmarkReport> Measure(BenchmarkPlan plan,Action<BenchmarkProgress>? progress,CancellationToken ct,IReadOnlyDictionary<string,string>? proofs=null)
    {
        if(!_guard||!Probe)throw new UserError("综合测速需要支持 Route4 的独立测速进程。");
        plan.Validate();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token,ct);
        using var request=new HttpRequestMessage(HttpMethod.Post,"oneclash/measure");
        request.Content=JsonContent.Create(new{epoch=_epoch,proofs,plan.Names,plan.Address,plan.Target,plan.Cap,plan.Budget,
            plan.Timeout,plan.DownloadOnly});
        using var response=await _client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
        if(!response.IsSuccessStatusCode)throw new UserError("无法启动测速，请检查目标与预算。");
        await using var stream=await response.Content.ReadAsStreamAsync(limit.Token);
        using var reader=new StreamReader(stream);
        var rows=new Dictionary<string,BenchmarkRow>();
        long bytes=0;
        while(true)
        {
            limit.CancelAfter(TimeSpan.FromSeconds(85));
            var line=await reader.ReadLineAsync(limit.Token);
            ct.ThrowIfCancellationRequested();
            if(line==null||line.Length>65536||JsonSerializer.Deserialize<BenchmarkProgress>(line) is not {} next)
                throw new UserError("测速进程在完成前退出。");
            if(next.Item is {} row)
            {
                if(!plan.Names.Contains(row.Name)||!rows.TryAdd(row.Name,row)||row.Bytes<0||row.Bytes>row.Limit||row.Limit>plan.Cap)
                    throw new UserError("内核返回了不匹配的测速结果。");
                bytes+=row.Bytes;
            }
            if(next.Finished!=rows.Count||bytes!=next.Used||next.Reserved<0||next.Reserved>plan.Budget-bytes||
                next.End!=(next.Item==null)||next.Skipped<0||next.End&&(next.Reserved!=0||next.Skipped+next.Finished!=plan.Names.Length))
                throw new UserError("测速结果与流量预算不符。");
            progress?.Invoke(next);
            if(next.End)
                return new(plan.Names.Where(rows.ContainsKey).Select(n=>rows[n]).ToList(),bytes,next.Skipped);
        }
    }
}
#endif
