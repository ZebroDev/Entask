using Microsoft.AspNetCore.Http.Metadata;

namespace Entask.Api.Options;

/// <summary>
/// 單一端點的請求 body 上限（Kestrel 會讀這份 metadata 覆寫全域
/// <c>MaxRequestBodySize</c>）。附件與頭像共用同一個形狀——兩者都是 multipart 上傳，
/// 而全域上限刻意維持 1 MiB（JSON 端點不需要更大）。
///
/// ★ 這個型別原本是 <c>AttachmentEndpoints</c> 的 private nested class；2026-12-13
///   頭像端點補上限時抽出來共用。**不要**改回兩個各自宣告的 nested class：兩份的
///   `MaxRequestBodySize` 一旦漂移，只有真 Kestrel 看得到，TestServer 不會紅。
/// </summary>
internal sealed class RequestSizeLimitMetadata(long maxRequestBodySize) : IRequestSizeLimitMetadata
{
    public long? MaxRequestBodySize { get; } = maxRequestBodySize;
}
