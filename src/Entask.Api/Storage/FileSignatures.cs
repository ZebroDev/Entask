namespace Entask.Api.Storage;

/// <summary>
/// 上傳檔案的魔數（magic bytes）檢查（M4，2026-12-13）。
///
/// `Content-Type` 與副檔名都是**呼叫端說的**；沒有魔數檢查時，一個 HTML／執行檔可以
/// 自稱 `image/png` 存進來、之後再以 `image/png` 被下載。回應已全域帶
/// `X-Content-Type-Options: nosniff`（`Program.cs`），所以那不是現成的 XSS；這一道是
/// 讓「存進來的東西」與「宣告的型態」一致，屬縱深防禦。
///
/// **純文字與 CSV 刻意不驗**：它們沒有可靠的魔數，內容可以是任何編碼（例如 Big5 的
/// CSV）——硬套「必須是 UTF-8」會把合法檔案判死。其餘型態一律 fail-closed：認不得的
/// `Content-Type` 回 <c>false</c>。
/// </summary>
public static class FileSignatures
{
    /// <summary>需要探查的位元組數：WebP 的 `WEBP` 標記落在位移 8–11。</summary>
    public const int ProbeLength = 12;

    /// <summary>
    /// 檔頭是否符合 <paramref name="contentType"/> 的簽章。`head` 可以短於檔頭
    /// （檔案比 <see cref="ProbeLength"/> 還小）：不足的簽章一律不匹配。
    /// </summary>
    public static bool Matches(string contentType, ReadOnlySpan<byte> head) => contentType switch
    {
        "image/png" => StartsWith(head, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        "image/jpeg" => StartsWith(head, [0xFF, 0xD8, 0xFF]),
        "image/gif" => StartsWith(head, "GIF87a"u8) || StartsWith(head, "GIF89a"u8),
        // 位移 8–11 是 `WEBP`：slice 的長度需求要寫出來（12），不要借用 `ProbeLength`
        // ——它是有文件說明可調的常數，調小之後這個 slice 會變成 500（複閱，2026-12-13）。
        "image/webp" => head.Length >= 12
            && StartsWith(head, "RIFF"u8)
            && head[8..12].SequenceEqual("WEBP"u8),
        "application/pdf" => StartsWith(head, "%PDF-"u8),
        "application/zip"
            or "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
            or "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
            => StartsWith(head, [0x50, 0x4B, 0x03, 0x04]),
        "application/msword" or "application/vnd.ms-excel"
            => StartsWith(head, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]),
        // 沒有可靠魔數的純文字型態：見類別摘要。
        "text/plain" or "text/csv" => true,
        _ => false,
    };

    private static bool StartsWith(ReadOnlySpan<byte> head, ReadOnlySpan<byte> prefix) =>
        head.StartsWith(prefix);
}
