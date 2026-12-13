using Entask.Api.Storage;
using Entask.Infrastructure.Storage;

namespace Entask.Tests;

/// <summary>
/// M4（2026-12-13）：白名單裡的**每一個**型態都要有一個可通過的檔頭測試。
/// 目前只有 attachment 的請求測試走過 PNG／PDF；漏掉一種映射時合法上傳會被 400
/// （availability，不是 bypass），而請求測試只看得到自己送的那兩種。
/// `FileSignatures.Matches` 是單一出口，最便宜的守門員就是在這裡逐型態打一次。
/// </summary>
public class FileSignaturesTests
{
    public static TheoryData<string, byte[]> KnownSignatures => new()
    {
        { "image/png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x00] },
        { "image/jpeg", [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01] },
        { "image/gif", "GIF89a...."u8.ToArray() },
        { "image/webp", [0x52, 0x49, 0x46, 0x46, 0x00, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50] },
        { "application/pdf", "%PDF-1.7"u8.ToArray() },
        { "text/plain", "hello, 任何編碼都可以"u8.ToArray() },
        { "text/csv", "a,b\n1,2\n"u8.ToArray() },
        { "application/zip", [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00] },
        { "application/msword", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00, 0x00, 0x00, 0x00] },
        { "application/vnd.ms-excel", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00, 0x00, 0x00, 0x00] },
        { "application/vnd.openxmlformats-officedocument.wordprocessingml.document", [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x06, 0x00] },
        { "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x06, 0x00] },
    };

    [Theory]
    [MemberData(nameof(KnownSignatures))]
    public void KnownSignature_Matches(string contentType, byte[] head) =>
        Assert.True(FileSignatures.Matches(contentType, head));

    /// <summary>
    /// 白名單與這張表的型態必須逐一對應：新增白名單型態而忘了在這裡補 signature 時，
    /// fail-closed 會讓那個型態的合法上傳全部 400。這支就是那個提醒。
    /// </summary>
    [Fact]
    public void EveryAllowlistedContentType_HasAKnownSignature()
    {
        var covered = KnownSignatures.Select(row => (string)row[0]).OrderBy(x => x);
        Assert.Equal(AttachmentStore.AllowedContentTypes.OrderBy(x => x), covered);
    }

    [Theory]
    [InlineData("image/png")]
    [InlineData("image/jpeg")]
    [InlineData("image/gif")]
    [InlineData("image/webp")]
    [InlineData("application/pdf")]
    [InlineData("application/zip")]
    [InlineData("application/msword")]
    public void WrongBytes_DoNotMatch(string contentType) =>
        Assert.False(FileSignatures.Matches(contentType, "this is not that file type"u8));

    [Fact]
    public void ShortHead_DoesNotMatch()
    {
        // 檔案比 probe 還小：不足的簽章一律不匹配（不是「先讀到多少算多少」）。
        Assert.False(FileSignatures.Matches("image/png", [0x89, 0x50]));
        Assert.False(FileSignatures.Matches("application/pdf", "%PD"u8));
        Assert.False(FileSignatures.Matches("image/webp", "RIFF"u8)); // < 12：位移 8–11 不存在
    }

    [Fact]
    public void WebP_RequiresTheMarkerAtOffsetEight()
    {
        // RIFF 只是容器殼；`WEBP` 在位移 8–11 才是 WebP。一個 RIFF/WAVE 不能冒充圖片。
        byte[] wav = [0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x41, 0x56, 0x45];
        Assert.False(FileSignatures.Matches("image/webp", wav));
    }

    [Fact]
    public void UnknownContentType_IsFailClosed()
    {
        // 呼叫端自稱的型態不在允許清單時，即使檔頭看起來無害也回 false。
        Assert.False(FileSignatures.Matches("application/octet-stream", [0x50, 0x4B, 0x03, 0x04]));
        Assert.False(FileSignatures.Matches("image/svg+xml", "<svg>"u8));
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("text/csv")]
    public void PlainTextTypes_AreExemptFromMagicBytes(string contentType)
    {
        // 純文字沒有可靠的魔數（Big5／UTF-16 都是合法輸入）⇒ 刻意不驗。
        Assert.True(FileSignatures.Matches(contentType, [0x00, 0xFF, 0x00, 0x01]));
        Assert.True(FileSignatures.Matches(contentType, ReadOnlySpan<byte>.Empty));
    }
}
