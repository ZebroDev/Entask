using Entask.Core;

namespace Entask.Api.Endpoints;

/// <summary>
/// **404、401、429 與 500 的唯一產生點**。**不得寫成 <c>Results.NotFound(...)</c>／
/// <c>Results.Unauthorized()</c>／<c>Results.StatusCode(429)</c>／<c>Results.StatusCode(500)</c>**
/// ——閘門 <c>web/scripts/check-error-codes.mjs</c> 的規則 R1／R8／R15–R21 與 429 那一族一律違規
/// （設計 §5 Gate A），包含這個檔案自己，所以這裡走 <c>Results.Json(..., statusCode:)</c>：
/// 與 403 那批的 12 處手寫站點同一個形狀，在 wire 上與 <c>Results.NotFound(value)</c> 逐位元相同。
///
/// 閘門的 R4 釘住「全庫 <c>StatusCodes.Status404NotFound</c> 恰好一處」、R14 釘住
/// 「<c>StatusCodes.Status401Unauthorized</c> 恰好一處」、R15 釘住
/// 「<c>StatusCodes.Status500InternalServerError</c> 恰好一處」，就是下面那三行
/// ——單一產生點沒有白名單檔，靠的是 <c>check:query-filters</c> 那個「恰好一處」的既有慣例。
/// 429 那一族同形（該族規則的編號見閘門檔，別寫死在這裡）。
///
/// **401 與 500 為什麼有兩個入口、卻仍然只有一個產生點**：端點手上是 <c>IResult</c>，而
/// <c>RequireProjectPermission</c> 篩選器、JwtBearer 的 <c>OnChallenge</c> 與 <c>Program.cs</c>
/// 的全域例外中介層手上只有 <c>HttpContext</c>。兩個入口都走下面同一個
/// <c>ExecuteUnauthorizedAsync</c>／<c>ExecuteInternalErrorAsync</c>，
/// 所以「兩個入口」不會變成兩份 wire 形狀（404 只有一個入口，是因為它沒有非 IResult 的呼叫端）。
///
/// **429 的兩個入口收斂到同一個 <c>ExecuteTooManyRequestsAsync</c>**：限流器的
/// <c>OnRejected</c> 手上只有 <c>HttpContext</c>；2026-12-13 起 `/api/me/password` 的
/// 失敗限流是第一個端點側使用者（<c>IResult</c>）。兩者共用同一個 body 產生點，
/// 閘門 R25 仍恰好一處。**不要把端點那一側改成手寫 `Results.Json(..., statusCode: 429)`**
/// ——那會同時繞過這個產生點與 R22–R24。
///
/// **500 的第二個入口刻意不收 code 參數**（<see cref="WriteInternalErrorAsync"/>）：
/// 它唯一的呼叫端是例外中介層，而那一族**只有一個碼**、訊息固定。簽章上不留位置，
/// 「把例外資訊餵進 body」就變成**寫不出來**，而不是靠紀律不去寫。
/// </summary>
public static class ApiResults
{
    public static IResult NotFound(string code)
        => Results.Json(
            new { code, message = ErrorMessages.For(code) },
            statusCode: StatusCodes.Status404NotFound);

    public static IResult Unauthorized(string code) => new UnauthorizedJsonResult(code);

    /// <summary>
    /// 403 的共用 body（N16 的角色授予子集規則，2026-12-13）。與授權篩選器手寫的 403
    /// 站點同一個 code 與訊息；403 沒有「恰好一處」的閘門，這裡只是把新站點收成一個出口。
    /// </summary>
    public static IResult PermissionDenied() =>
        Results.Json(
            new { code = ErrorCodes.PermissionDenied, message = "你沒有存取這個資源的權限" },
            statusCode: StatusCodes.Status403Forbidden);

    /// <summary>
    /// 給沒有 <c>IResult</c> 可回的呼叫端（授權篩選器、<c>OnChallenge</c>）。
    /// 產生的回應與 <see cref="Unauthorized"/> **逐位元相同**。
    /// </summary>
    public static Task WriteUnauthorizedAsync(HttpContext context, string code)
        => ExecuteUnauthorizedAsync(context, code);

    private static Task ExecuteUnauthorizedAsync(HttpContext context, string code)
        => Results.Json(
            new { code, message = ErrorMessages.For(code) },
            statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);

    private sealed class UnauthorizedJsonResult(string code) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => ExecuteUnauthorizedAsync(httpContext, code);
    }

    /// <summary>
    /// 429 的**唯一入口**（見檔頭：這一族刻意不提供 <c>IResult</c> 版本）。
    /// 與 <see cref="InternalError"/> 同一個設計：**簽章上不留 code 的位置**——這一族只有一個碼，
    /// 要求呼叫端傳進來只會多一個「傳錯碼」的可能，而不會多一分彈性。
    /// </summary>
    public static Task WriteTooManyRequestsAsync(HttpContext context)
        => ExecuteTooManyRequestsAsync(context);

    /// <summary>
    /// 端點側的 429 入口（2026-12-13：`/api/me/password` 的失敗限流）。
    /// 與 <see cref="WriteTooManyRequestsAsync"/> 逐位元相同——兩者都走
    /// <see cref="ExecuteTooManyRequestsAsync"/>。
    /// </summary>
    public static IResult TooManyRequests() => new TooManyRequestsJsonResult();

    private sealed class TooManyRequestsJsonResult : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => ExecuteTooManyRequestsAsync(httpContext);
    }

    private static Task ExecuteTooManyRequestsAsync(HttpContext context)
        => Results.Json(
            new { code = ErrorCodes.RequestTooManyRequests, message = ErrorMessages.For(ErrorCodes.RequestTooManyRequests) },
            statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(context);

    /// <summary>
    /// 500 的端點側入口。**呼叫端只餵 code、不餵訊息**——訊息一律來自
    /// <see cref="ErrorMessages"/>，所以 500 的 body 只可能是那張表上的固定措辭。
    /// </summary>
    public static IResult InternalError(string code) => new InternalErrorJsonResult(code);

    /// <summary>
    /// 給沒有 <c>IResult</c> 可回的呼叫端（<c>Program.cs</c> 的全域例外中介層）。
    /// 產生的回應與 <see cref="InternalError"/> **逐位元相同**。
    /// </summary>
    public static Task WriteInternalErrorAsync(HttpContext context)
        => ExecuteInternalErrorAsync(context, ErrorCodes.ServerInternalError);

    private static Task ExecuteInternalErrorAsync(HttpContext context, string code)
        => Results.Json(
            new { code, message = ErrorMessages.For(code) },
            statusCode: StatusCodes.Status500InternalServerError).ExecuteAsync(context);

    private sealed class InternalErrorJsonResult(string code) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => ExecuteInternalErrorAsync(httpContext, code);
    }
}
