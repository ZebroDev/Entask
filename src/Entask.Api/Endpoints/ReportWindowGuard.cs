using Entask.Core;
using Entask.Performance;

namespace Entask.Api.Endpoints;

/// <summary>
/// 報表窗框的共用驗證（M5，2026-12-13）：六條帶 <c>from</c>／<c>to</c> 的報表路由
/// （專案 2 條、團隊 4 條）原本各自複製同一段檢查。
///
/// **單邊界**：JSON 報表刻意支援「只給 `from`（從那天起）」與「只給 `to`（到那天為止）」
/// ——`ReportTests.Report_TimeWindow_FiltersEffortOnly` 與 `Report_ToBound_FiltersEffortOnly`
/// 釘著這個語意。**匯出**路由則只接受「兩邊都給」或「兩邊都不給」（全期）：單邊界匯出
/// 沒有產品用途，而且會把 366 天 guardrail 繞過去（`from=1900-01-01` 等同全期）。
/// **全期匯出維持刻意開放**（前端 `windowParams` 的 `all` 回空字串），所以 366 天是
/// 護欄、不是權限邊界——能匯出全期的呼叫者本來就看得到全期資料。
///
/// 回傳 `null` ＝ 合法。錯誤碼與訊息沿用既有契約（`request.invalid` 是
/// `check:message-values` 唯一宣告的粗粒度碼）。
/// </summary>
internal static class ReportWindowGuard
{
    public static IResult? Validate(DateTime? from, DateTime? to, bool requireBothOrNeither = false)
    {
        if (requireBothOrNeither && (from is null) != (to is null))
            return Results.BadRequest(new
            {
                code = ErrorCodes.RequestInvalid,
                message = "from 與 to 須同時提供或同時省略",
            });
        if (from is not null && to is not null && from >= to)
            return Results.BadRequest(new { code = ErrorCodes.RequestInvalid, message = "from 須早於 to" });
        if (from is not null && to is not null && (to.Value - from.Value).TotalDays > WorkLogQueries.MaxRangeDays)
            return Results.BadRequest(new
            {
                code = ErrorCodes.QueryRangeTooLong,
                message = $"查詢的期間不可超過 {WorkLogQueries.MaxRangeDays} 天",
                @params = new { max = WorkLogQueries.MaxRangeDays }
            });
        return null;
    }
}
