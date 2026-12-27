using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Shiye;

internal enum ModelTask { Report, Repositories, References, Discussion, Test }
internal delegate void UsageSink(string service,ModelTask task,TokenCount count);

// Cache hits are part of input. Never count the same tokens twice or estimate usage from character counts.
internal sealed record TokenCount(long? Input, long? Output, long? Cached, long? Total)
{
    public static readonly TokenCount Unknown = new(null,null,null,null);

    static long? Number(JsonElement obj,string key) =>
        obj.ValueKind==JsonValueKind.Object && obj.TryGetProperty(key,out var el) && el.ValueKind==JsonValueKind.Number &&
        el.TryGetInt64(out var n) && n is >=0 and <=1_000_000_000_000 ? n : null;

    internal static TokenCount FromResponse(JsonElement root)
    {
        if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("usage",out var data)
            || data.ValueKind!=JsonValueKind.Object) return Unknown;
        var input=Number(data,"prompt_tokens")??Number(data,"input_tokens");
        var output=Number(data,"completion_tokens")??Number(data,"output_tokens");
        long? cached=Number(data,"prompt_cache_hit_tokens")??Number(data,"cached_input_tokens");
        if(data.TryGetProperty("prompt_tokens_details",out var details)||data.TryGetProperty("input_tokens_details",out details))
            cached??=Number(details,"cached_tokens");
        var total=Number(data,"total_tokens")??(input+output);
        if(total==null)return Unknown;
        if(cached>input || input==null)cached=null;
        return new(input,output,cached,total);
    }

    internal static IEnumerable<TokenCount> FromCodex(string jsonl)
    {
        bool found=false;
        foreach(var line in jsonl.Split('\n',StringSplitOptions.RemoveEmptyEntries))
        {
            TokenCount count;
            try
            {
                using var ev=JsonDocument.Parse(line);
                var root=ev.RootElement;
                if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("type",out var type) ||
                    type.ValueKind!=JsonValueKind.String || type.GetString()!="turn.completed")continue;
                count=FromResponse(root);
            }
            catch(JsonException){continue;}
            found=true;
            yield return count;
        }
        if(!found)yield return Unknown;
    }
}

internal sealed record UsageSummary(long Calls,long Missing,long? Total,long? Input,long? Output,long? Cached)
{
    public static UsageSummary Sum(IEnumerable<UsageSummary> values)
    {
        var rows=values.ToArray();
        long? Add(Func<UsageSummary,long?> pick) => rows.Any(r=>pick(r).HasValue) ? rows.Sum(pick) : null;
        return new(rows.Sum(r=>r.Calls),rows.Sum(r=>r.Missing),Add(r=>r.Total),Add(r=>r.Input),
            Add(r=>r.Output),Add(r=>r.Cached));
    }
}

internal sealed record UsageGroup(string Name,UsageSummary Usage);
internal sealed record UsageReport(UsageSummary Totals,UsageGroup[] Services,UsageGroup[] Tasks);

internal sealed partial class Library
{
    internal UsageSink Meter(string? itemId) => (service,task,count)=>RecordUsage(itemId,service,task,count,DateTimeOffset.UtcNow);

    internal void RecordUsage(string? itemId,string service,ModelTask task,TokenCount tokens,DateTimeOffset when)
    {
        lock(gate)
        {
            try
            {
                static object Db(long? n)=>n.HasValue ? n.Value : DBNull.Value;
                using var cmd=Command("""
                    INSERT INTO model_usage(time_ms,item_id,service,task,input,output,cached,total)
                    VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7)
                    """,when.ToUnixTimeMilliseconds(),(object?)itemId??DBNull.Value,service,task.ToString(),
                    Db(tokens.Input),Db(tokens.Output),Db(tokens.Cached),Db(tokens.Total));
                cmd.ExecuteNonQuery();
                Interlocked.Increment(ref revision);
            }
            catch(SqliteException ex){Paths.Warn("usage",ex);}
        }
    }

    const string Stats="count(*),count(*)-count(total),sum(total),sum(input),sum(output),sum(cached)";
    static UsageSummary Counts(SqliteDataReader r)
    {
        long? N(int n) => r.IsDBNull(n) ? null : r.GetInt64(n);
        return new(r.GetInt64(0),r.GetInt64(1),N(2),N(3),N(4),N(5));
    }

    UsageSummary ItemUsage(string id)
    {
        using var cmd=Command($"SELECT {Stats} FROM model_usage WHERE item_id=$p0",id);
        using var reader=cmd.ExecuteReader();
        reader.Read();
        return Counts(reader);
    }

    public UsageReport Usage(string? period)
    {
        long since=period switch {
            "today"=>new DateTimeOffset(DateTime.Today).ToUnixTimeMilliseconds(),
            "month"=>new DateTimeOffset(DateTime.Today.AddDays(-29)).ToUnixTimeMilliseconds(),
            "all" or null=>0,
            _=>throw new InputException("未知的统计周期。")
        };
        lock(gate)
        {
            using var cmd=Command($"SELECT {Stats}, service,task FROM model_usage WHERE time_ms>=$p0 GROUP BY service,task",since);
            using var reader=cmd.ExecuteReader();
            var rows=new List<(string Service,string Task,UsageSummary Counts)>();
            while(reader.Read())rows.Add((reader.GetString(6),reader.GetString(7),Counts(reader)));
            UsageGroup[] Groups(bool byService)=>rows.GroupBy(r=>byService?r.Service:r.Task)
                .Select(g=>new UsageGroup(g.Key,UsageSummary.Sum(g.Select(x=>x.Counts))))
                .OrderByDescending(g=>g.Usage.Total).ThenBy(g=>g.Name).ToArray();
            return new(UsageSummary.Sum(rows.Select(r=>r.Counts)),Groups(true),Groups(false));
        }
    }
}
