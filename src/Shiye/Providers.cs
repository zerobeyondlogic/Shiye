using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Shiye;

// The persisted settings only contain the encrypted value. Only ProviderView goes to the WebView.
internal sealed record ApiProfile(string BaseUrl, string Model, bool Images, string? ProtectedKey = null);
internal sealed record ProviderView(string BaseUrl, string Model, bool Images, bool HasKey);
internal sealed record ProviderChange(string Provider, string? BaseUrl=null, string? Model=null, bool Images=false,
    string? ApiKey=null)
{
    public override string ToString() => "Provider configuration";
}

internal static class Providers
{
    public const string DeepSeekUrl = "https://api.deepseek.com";
    public const string Flash = "deepseek-flash";
    static readonly ApiProfile DefaultDeepSeek = new(DeepSeekUrl,Flash,false);
    static readonly ApiProfile DefaultCompatible = new("","",false);

    static ProviderView View(ApiProfile profile) => new(profile.BaseUrl,profile.Model,profile.Images,
        !string.IsNullOrEmpty(profile.ProtectedKey));

    public static object Describe(Preferences prefs) => new {
        provider=prefs.Provider,
        label=prefs.Provider switch { "codex"=>"Codex", "deepseek"=>"DeepSeek", "compatible"=>"兼容 API", _=>"仅保存" },
        deepSeek=View(prefs.DeepSeek ?? DefaultDeepSeek),
        compatible=View(prefs.Compatible ?? DefaultCompatible)
    };

    static Uri Endpoint(string? raw)
    {
        string input=(raw??"").Trim();
        if (input.Length is 0 or > 1024 || input.Any(char.IsControl) || input.IndexOfAny(['\\','?','#'])>=0 ||
            !Uri.TryCreate(input,UriKind.Absolute,out var uri) || !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.Scheme!="https" && !(uri.Scheme=="http" && uri.IsLoopback) || uri.Port==0)
            throw new InputException("请填写 HTTPS 接口地址。仅本机回环地址可使用 HTTP。地址中不能包含账号或参数。");
        return uri;
    }

    // Bind each secret to the selected service and exact normalized URL, including the path.
    static byte[] Entropy(string provider, string url) => Encoding.UTF8.GetBytes("Shiye/1\n"+provider+"\n"+url);

    static string Protect(string value, string provider,string url)
    {
        var bytes=Encoding.UTF8.GetBytes(value);
        try
        {
            return Convert.ToBase64String(ProtectedData.Protect(bytes,Entropy(provider,url),DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException) { throw new InputException("Windows 未能保护密钥。请检查当前用户配置。"); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static string Key(string provider, ApiProfile profile)
    {
        if(string.IsNullOrEmpty(profile.ProtectedKey))return "";
        try
        {
            var clear=ProtectedData.Unprotect(Convert.FromBase64String(profile.ProtectedKey),
                Entropy(provider,profile.BaseUrl),DataProtectionScope.CurrentUser);
            try { return Encoding.UTF8.GetString(clear); }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        catch(Exception ex) when(ex is CryptographicException or FormatException)
        { throw new CaptureException("当前 Windows 用户无法读取密钥，请在设置中重新填写。"); }
    }

    public static Preferences Configure(Preferences prefs,ProviderChange change)
    {
        if(change.Provider is "local" or "codex") return prefs with{Provider=change.Provider};
        if(change.Provider is not ("deepseek" or "compatible"))throw new InputException("未知的分析服务。");
        bool deepSeek=change.Provider=="deepseek";
        var old=deepSeek ? prefs.DeepSeek : prefs.Compatible;
        var endpoint=Endpoint(deepSeek ? DeepSeekUrl : change.BaseUrl);
        string url=endpoint.AbsoluteUri.TrimEnd('/');
        const string suffix="/chat/completions";
        if(url.EndsWith(suffix,StringComparison.Ordinal))url=url[..^suffix.Length].TrimEnd('/');
        string model=(change.Model??"").Trim();
        if(model.Length==0 && deepSeek) model=Flash;
        if(!Regex.IsMatch(model,@"\A[\p{L}\p{N}][\p{L}\p{N}._:@/+~-]{0,159}\z") ||
            model.StartsWith("sk-",StringComparison.OrdinalIgnoreCase))
            throw new InputException("请填写模型 ID，例如 deepseek-flash。");
        var key=(change.ApiKey??"").Trim();
        if (key.Length>2048 || key.Any(ch=>ch<'!'||ch>'~'))throw new InputException("密钥格式不正确，请粘贴完整的 API Key。");
        string? encrypted=key.Length>0 ? Protect(key,change.Provider,url) :
            old?.BaseUrl==url ? old.ProtectedKey : null;
        if (string.IsNullOrEmpty(encrypted) && !endpoint.IsLoopback)
            throw new InputException(old?.ProtectedKey!=null ? "服务地址已更改，请重新填写此地址的密钥。" : "请填写 API Key。");
        if(deepSeek && model=="deepseek-v4-pro" && change.Images)
            throw new InputException("此模型不支持配图，请关闭发送配图或选择 deepseek-flash。");
        var profile=new ApiProfile(url,model,change.Images,encrypted);
        return deepSeek ? prefs with{Provider="deepseek",DeepSeek=profile} : prefs with{Provider="compatible",Compatible=profile};
    }

    public static Preferences Forget(Preferences prefs,string provider)
    {
        var next=provider switch {
            "deepseek"=>prefs with{DeepSeek=null},
            "compatible"=>prefs with{Compatible=null},
            _=>throw new InputException("该服务没有可清除的 API 配置。")
        };
        return prefs.Provider==provider ? next with{Provider="local"} : next;
    }

    public static ChatApi Client(Preferences prefs,HttpClient? http=null,UsageSink? meter=null)
    {
        var profile=prefs.Provider switch { "deepseek"=>prefs.DeepSeek,"compatible"=>prefs.Compatible,_=>null };
        if(profile==null)throw new CaptureException("请在设置中配置分析服务。");
        return new ChatApi(prefs.Provider,profile,http,meter);
    }

    public static IAnalyzer? ForJob(StorePaths paths,Preferences prefs,UsageSink? meter=null) => prefs.Provider switch {
        "local"=>null,
        "codex"=>new AnalysisEngine(paths,new Codex(paths,meter)),
        _=>new AnalysisEngine(paths,Client(prefs,meter:meter))
    };
}
