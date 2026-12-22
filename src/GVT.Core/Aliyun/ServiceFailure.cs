using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text.RegularExpressions;

using static GVT.Core.Localization.Loc;

namespace GVT.Core.Aliyun;

/// <summary>调用百炼失败的原因（只分到“用户该做什么”这一层）。</summary>
public enum FailureKind
{
    None,
    /// <summary>连不上：断网、DNS、代理、连接被切断。网络恢复后自己会好。</summary>
    Network,
    /// <summary>等太久没有回应：可能是网络慢，也可能只是平台慢。</summary>
    Timeout,
    /// <summary>Key 填错、被删除或地域不对。</summary>
    KeyInvalid,
    /// <summary>阿里云账号欠费。</summary>
    Arrears,
    /// <summary>免费额度用完，并且控制台开着“仅使用免费额度”。</summary>
    FreeQuota,
    /// <summary>没开通百炼，或者这个 Key 不允许用这个模型。</summary>
    NoAccess,
    /// <summary>请求太频繁，过一会儿自己会好。</summary>
    RateLimit,
    Other,
}

/// <summary>把各种接口（HTTP、WebSocket、任务消息）的错误归成 FailureKind，并给出用户看得懂的说明。</summary>
public static partial class ServiceFailure
{
    public const string BillingUrl = "https://usercenter2.aliyun.com/home";
    public const string ConsoleUrl = "https://bailian.console.aliyun.com/";

    /// <summary>不会自己好、要用户去处理的。</summary>
    public static bool NeedsUser(FailureKind k) => k is FailureKind.KeyInvalid or FailureKind.Arrears or FailureKind.FreeQuota or FailureKind.NoAccess;

    /// <remarks>
    /// 错误码取自百炼官方错误码文档。欠费的消息里也带 “Access denied”，免费额度用完返回的是 403，所以这两个要排在没有权限前面。
    /// </remarks>
    public static FailureKind Classify(Exception ex)
    {
        var chain = new List<Exception>();
        for (var e = ex; e != null && chain.Count < 8; e = e is AggregateException { InnerExceptions.Count: > 0 } a ? a.InnerExceptions[0] : e.InnerException) chain.Add(e);
        var text = string.Join("\n", chain.Select(e => e.Message));
        bool Has(string s) => text.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (Has("Arrearage") || Has("account is in good standing")) return FailureKind.Arrears;
        if (Has("FreeTierOnly") || Has("free tier of the model has been exhausted")) return FailureKind.FreeQuota;
        if (Has("InvalidApiKey") || Has("invalid_api_key") || Has("Incorrect API key") || Has("Invalid API-key")) return FailureKind.KeyInvalid;
        if (Has("Throttling") || Has("insufficient_quota") || Has("limit_requests")) return FailureKind.RateLimit;
        if (Has("AccessDenied") || Has("access_denied") || Has("ModelNotFound") || Has("model_not_found")) return FailureKind.NoAccess;

        var status = chain.OfType<HttpRequestException>().Select(e => (int?)e.StatusCode).FirstOrDefault(s => s != null)
            ?? (StatusInText().Match(text) is { Success: true } m ? int.Parse(m.Groups[1].Value) : null);
        switch (status)
        {
            case 401: return FailureKind.KeyInvalid;
            case 403: return FailureKind.NoAccess;
            case 429: return FailureKind.RateLimit;
            case >= 400: return FailureKind.Other;
        }
        if (chain.Any(e => e is TimeoutException or OperationCanceledException)) return FailureKind.Timeout;
        if (chain.Any(e => e is SocketException or HttpRequestException or WebSocketException or IOException) || Has("连接已断开")) return FailureKind.Network;
        return FailureKind.Other;
    }

    // “翻译请求失败 HTTP 401: …”、“识别失败 403: …”、WebSocket 握手的 “The server returned status code '401' when …”
    [GeneratedRegex(@"(?:HTTP |失败 |status code ')([1-5]\d\d)\b")]
    private static partial Regex StatusInText();

    public static string Title(FailureKind k) => k switch
    {
        FailureKind.Network => T("连不上阿里云百炼"),
        FailureKind.Timeout => T("阿里云百炼响应太慢"),
        FailureKind.KeyInvalid => T("API Key 无效"),
        FailureKind.Arrears => T("阿里云账号欠费"),
        FailureKind.FreeQuota => T("模型的免费额度用完了"),
        FailureKind.NoAccess => T("没有权限使用需要的模型"),
        FailureKind.RateLimit => T("请求太频繁，被平台限流"),
        _ => T("阿里云百炼返回了错误"),
    };

    /// <summary>该怎么处理。</summary>
    public static string Advice(FailureKind k) => k switch
    {
        FailureKind.Network => T("请检查网络；开着代理或加速器的话，确认它没有拦截 aliyuncs.com。"),
        FailureKind.Timeout => T("可能是网络慢，稍等再试。"),
        FailureKind.KeyInvalid => T("可能填错了、被删除了，或者不是“华北 2（北京）”地域的 Key。请在“设备与接入”里重新填写，再重新开始翻译。"),
        FailureKind.Arrears => T("给阿里云账号充值后会自动恢复，不用重启软件。"),
        FailureKind.FreeQuota => T("在百炼控制台关闭“仅使用免费额度”后就能继续用（之后按量付费）。"),
        FailureKind.NoAccess => T("请确认已经开通百炼，并且这个 Key 的权限没有限制可用的模型。"),
        FailureKind.RateLimit => T("稍等一会儿会自己恢复。"),
        _ => "",
    };

    /// <summary>去哪处理（没有对应网页时为 null）。</summary>
    public static string? Url(FailureKind k) => k switch
    {
        FailureKind.Arrears => BillingUrl,
        FailureKind.FreeQuota or FailureKind.NoAccess => ConsoleUrl,
        _ => null,
    };
}
