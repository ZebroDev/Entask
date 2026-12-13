using System.Security.Claims;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Entask.Api.Authorization;
using Entask.Api.Options;
using Entask.Api.Storage;
using Entask.Core;
using Entask.Core.Abstractions;
using Entask.Core.Entities;
using Entask.Identity.Models;
using Entask.Infrastructure.Data;
using Entask.Infrastructure.Storage;

namespace Entask.Api.Endpoints;

public static class AttachmentEndpoints
{
    // 20 MiB 單檔上限；multipart body 上限 = 20 MiB + 1 MiB（boundary 與欄位標頭 overhead）。
    // 總 body 上限由本端點的 per-endpoint RequestSizeLimitMetadata 提供（全域 Kestrel 1 MiB
    // 只在此端點豁免）；FormOptions.MultipartBodyLengthLimit 是「每個 multipart section」的
    // 上限，在 Program.cs 也指向同一個值。兩個上限都以 AttachmentLimits 為單一來源。

    private sealed class RequestSizeLimitMetadata(long maxRequestBodySize) : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize { get; } = maxRequestBodySize;
    }

    public static IEndpointRouteBuilder MapAttachments(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/cards/{cardId:guid}/attachments", async (Guid cardId, HttpRequest request, ClaimsPrincipal principal,
            EntaskDbContext db, IAttachmentStore store, IActivityService activity) =>
        {
            var card = await db.Cards.FirstOrDefaultAsync(c => c.Id == cardId);
            if (card is null) return ApiResults.NotFound(ErrorCodes.CardNotFound);
            if (!request.HasFormContentType)
                return Results.BadRequest(new { code = ErrorCodes.RequestInvalid, message = "必須以 multipart/form-data 上傳" });
            if (request.ContentLength is > AttachmentLimits.MaxMultipartBodySize)
                return Results.BadRequest(new { code = ErrorCodes.RequestBodyTooLarge, message = "請求的資料量過大或格式錯誤" });
            IFormFile? file;
            try
            {
                var form = await request.ReadFormAsync();
                file = form.Files.FirstOrDefault();
            }
            catch (InvalidDataException)
            {
                // multipart 解析失敗（含單一 section 超過 21 MiB；總 body 由 endpoint metadata 先擋）
                return Results.BadRequest(new { code = ErrorCodes.RequestBodyTooLarge, message = "請求的資料量過大或格式錯誤" });
            }
            if (file is null) return Results.BadRequest(new { code = ErrorCodes.RequestInvalid, message = "缺少檔案" });

            var contentType = file.ContentType.Contains(';')
                ? file.ContentType[..file.ContentType.IndexOf(';')].Trim()
                : file.ContentType;
            if (file.Length > AttachmentLimits.MaxFileSize) return Results.BadRequest(new { code = ErrorCodes.AttachmentTooLarge, message = "檔案超過 20MB 上限", @params = new { max = AttachmentLimits.MaxFileSize / (1024 * 1024) } });
            if (!AttachmentStore.AllowedContentTypes.Contains(contentType))
                return Results.BadRequest(new { code = ErrorCodes.AttachmentUnsupportedType, message = "不支援的檔案型態" });

            // M4（2026-12-13）：Content-Type 是呼叫端說的——再驗一次檔頭。獨立開一條
            // 唯讀流探測，接下來的存檔用另一條流（`IFormFile.OpenReadStream()` 每次都回
            // 一個新的 view，互不影響）。
            await using (var probe = file.OpenReadStream())
            {
                var head = new byte[FileSignatures.ProbeLength];
                var headLength = await probe.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false);
                if (!FileSignatures.Matches(contentType, head.AsSpan(0, headLength)))
                    return Results.BadRequest(new { code = ErrorCodes.AttachmentUnsupportedType, message = "不支援的檔案型態" });
            }

            var extension = AttachmentStore.ContentTypeExtension(contentType);
            await using var stream = file.OpenReadStream();
            var stored = await store.SaveAsync(stream, extension);

            var attachment = new Attachment
            {
                CardId = cardId,
                UserId = BoardEndpoints.CurrentUserId(principal),
                FileName = AttachmentStore.SafeFileName(file.FileName, contentType),
                ContentType = contentType,
                Size = stored.Size,
                StoragePath = stored.StoragePath,
            };
            db.Attachments.Add(attachment);
            await db.SaveChangesAsync();
            await activity.AddAsync(cardId, attachment.UserId, ActivityTypes.AttachmentAdded,
                detail: new { attachmentId = attachment.Id, fileName = attachment.FileName });

            return Results.Ok(new
            {
                attachment.Id, attachment.FileName, attachment.ContentType, attachment.Size, attachment.CreatedAt,
            });
        }).WithMetadata(new RequestSizeLimitMetadata(AttachmentLimits.MaxMultipartBodySize))
          .RequireAuthorization().RequireProjectPermission(PermissionCodes.CardEdit);

        app.MapDelete("/api/cards/{cardId:guid}/attachments/{attachmentId:guid}", async (Guid cardId, Guid attachmentId,
            ClaimsPrincipal principal, EntaskDbContext db, IAttachmentStore store, IActivityService activity) =>
        {
            var attachment = await db.Attachments.FirstOrDefaultAsync(a => a.Id == attachmentId && a.CardId == cardId);
            if (attachment is null) return ApiResults.NotFound(ErrorCodes.AttachmentNotFound);

            var card = await db.Cards.FirstAsync(c => c.Id == cardId);
            if (card.CoverAttachmentId == attachmentId)
                card.CoverAttachmentId = null;

            db.Attachments.Remove(attachment);
            await db.SaveChangesAsync();
            try { store.Delete(attachment.StoragePath); } catch { /* ignore missing/locked files */ }
            await activity.AddAsync(cardId, BoardEndpoints.CurrentUserId(principal), ActivityTypes.AttachmentRemoved,
                detail: new { attachmentId, fileName = attachment.FileName });
            return Results.Ok();
        }).RequireAuthorization().RequireProjectPermission(PermissionCodes.CardEdit);

        app.MapGet("/api/attachments/{id:guid}", async (Guid id, ClaimsPrincipal principal,
            EntaskDbContext db, IAttachmentStore store, IPermissionChecker checker,
            UserManager<ApplicationUser> userManager) =>
        {
            var (_, sessionError) = await UserEndpoints.ResolveCurrentUserAsync(principal, userManager);
            if (sessionError is not null) return sessionError;

            var attachment = await db.Attachments.FirstOrDefaultAsync(a => a.Id == id);
            if (attachment is null) return ApiResults.NotFound(ErrorCodes.AttachmentNotFound);
            var projectId = await db.Cards.Where(c => c.Id == attachment.CardId)
                .Select(c => (Guid?)c.List.Board.ProjectId).FirstOrDefaultAsync();
            if (projectId is null) return ApiResults.NotFound(ErrorCodes.ProjectNotFound);

            var userId = BoardEndpoints.CurrentUserId(principal);
            var isAdmin = principal.FindFirstValue(Entask.Identity.AdminClaim.Type) == Entask.Identity.AdminClaim.Value;
            if (!isAdmin && !await checker.HasProjectPermissionAsync(userId, projectId.Value, PermissionCodes.CardRead))
                return Results.Json(new { code = ErrorCodes.PermissionDenied, message = "你沒有存取這個資源的權限" },
                    statusCode: StatusCodes.Status403Forbidden);

            if (!store.Exists(attachment.StoragePath)) return ApiResults.NotFound(ErrorCodes.AttachmentNotFound);
            var stream = store.OpenRead(attachment.StoragePath);
            var isImage = attachment.ContentType.StartsWith("image/");
            return isImage
                ? Results.File(stream, attachment.ContentType)
                : Results.File(stream, attachment.ContentType, AttachmentStore.SafeFileName(attachment.FileName, attachment.ContentType));
        }).RequireAuthorization();

        return app;
    }
}
