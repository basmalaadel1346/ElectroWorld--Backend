using ContentBL.DTOs;
using ContentBL.Interfaces;
using ContentDA.Entities;
using ContentDA.Interfaces;
using Shared.Common.Results;

namespace ContentBL.Services;

public class LessonContentService : ILessonContentService
{
    private readonly ILessonContentRepository _contentRepository;
    private readonly ILessonRepository _lessonRepository;
    private readonly IContentTypeRepository _contentTypeRepository;
    private readonly IImageStorageService _imageStorageService;
    private readonly ContentAccess _access;
    private readonly IUnitOfWork _unitOfWork;

    public LessonContentService(
        ILessonContentRepository contentRepository,
        ILessonRepository lessonRepository,
        IContentTypeRepository contentTypeRepository,
        IImageStorageService imageStorageService,
        ContentAccess access,
        IUnitOfWork unitOfWork)
    {
        _access = access;
        _contentRepository = contentRepository;
        _lessonRepository = lessonRepository;
        _contentTypeRepository = contentTypeRepository;
        _imageStorageService = imageStorageService;
        _unitOfWork = unitOfWork;
    }

    private static bool HasBody(string? content, string? mediaUrl) =>
        !string.IsNullOrWhiteSpace(content) || !string.IsNullOrWhiteSpace(mediaUrl);

    public async Task<Result<LessonContentResponse>> CreateAsync(
        int lessonId, CreateLessonContentRequest request, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        // Another university's lesson reads exactly like a missing one.
        if (await _lessonRepository.GetByIdAsync(lessonId, ct) is null
            || !await _access.CanManageLessonAsync(scope, lessonId, ct))
            return Result<LessonContentResponse>.Failure("الدرس غير موجود", ResultCodes.NotFound);

        if (!await _contentTypeRepository.ExistsAsync(request.ContentTypeId, ct))
            return Result<LessonContentResponse>.Failure("نوع المحتوى غير موجود");

        if (!HasBody(request.Content, request.MediaUrl))
            return Result<LessonContentResponse>.Failure("لازم يكون في نص أو صورة على الأقل");

        var nextOrder = await _contentRepository.GetMaxSortOrderAsync(lessonId, ct) + 1;

        var content = new LessonContent
        {
            LessonId = lessonId,
            ContentTypeId = request.ContentTypeId,
            Content = request.Content,
            MediaUrl = request.MediaUrl,
            SortOrder = nextOrder
        };

        await _contentRepository.AddAsync(content, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        return await ToResponseAsync(content, ct);
    }

    public async Task<Result<LessonContentResponse>> UpdateAsync(
        int contentId, UpdateLessonContentRequest request, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var content = await _contentRepository.GetByIdAsync(contentId, ct);
        if (content is null || !await _access.CanManageLessonContentAsync(scope, contentId, ct))
            return Result<LessonContentResponse>.Failure("عنصر المحتوى غير موجود", ResultCodes.NotFound);

        if (!await _contentTypeRepository.ExistsAsync(request.ContentTypeId, ct))
            return Result<LessonContentResponse>.Failure("نوع المحتوى غير موجود");

        if (!HasBody(request.Content, request.MediaUrl))
            return Result<LessonContentResponse>.Failure("لازم يكون في نص أو صورة على الأقل");

        if (content.MediaUrl != request.MediaUrl)
            _imageStorageService.DeleteImage(content.MediaUrl);

        content.ContentTypeId = request.ContentTypeId;
        content.Content = request.Content;
        content.MediaUrl = request.MediaUrl;

        await _unitOfWork.SaveChangesAsync(ct);
        return await ToResponseAsync(content, ct);
    }

    public async Task<Result> DeleteAsync(int contentId, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var content = await _contentRepository.GetByIdAsync(contentId, ct);
        if (content is null || !await _access.CanManageLessonContentAsync(scope, contentId, ct))
            return Result.Failure("عنصر المحتوى غير موجود", ResultCodes.NotFound);

        _imageStorageService.DeleteImage(content.MediaUrl);
        _contentRepository.Remove(content);

        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result> SwapOrderAsync(SwapLessonContentsOrderRequest request, ContentActor actor, CancellationToken ct = default)
    {
        if (request.FirstContentId == request.SecondContentId)
            return Result.Failure("مينفعش تبدل ترتيب العنصر بنفسه");

        var scope = await _access.ScopeAsync(actor, ct);

        var first = await _contentRepository.GetByIdAsync(request.FirstContentId, ct);
        var second = await _contentRepository.GetByIdAsync(request.SecondContentId, ct);

        if (first is null || second is null
            || !await _access.CanManageLessonContentAsync(scope, first.Id, ct)
            || !await _access.CanManageLessonContentAsync(scope, second.Id, ct))
            return Result.Failure("واحد من العنصرين غير موجود", ResultCodes.NotFound);

        if (first.LessonId != second.LessonId)
            return Result.Failure("مينفعش تبدل ترتيب عنصرين من درسين مختلفين");

        (first.SortOrder, second.SortOrder) = (second.SortOrder, first.SortOrder);

        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    
    public async Task<Result> ReorderAsync(
        int lessonId, ReorderLessonContentsRequest request, ContentActor actor, CancellationToken ct = default)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageLessonAsync(scope, lessonId, ct))
            return Result.Failure("الدرس ده مفيهوش عناصر محتوى", ResultCodes.NotFound);

        var contents = await _contentRepository.GetByLessonIdAsync(lessonId, ct);

        if (contents.Count == 0)
            return Result.Failure("الدرس ده مفيهوش عناصر محتوى", ResultCodes.NotFound);

        var validation = SortOrdering.Validate(request.OrderedIds, contents.Select(c => c.Id).ToList());
        if (!validation.IsSuccess)
            return validation;

        var positions = SortOrdering.Positions(request.OrderedIds);

        foreach (var content in contents)
            content.SortOrder = positions[content.Id];

        await _unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }

    private async Task<Result<LessonContentResponse>> ToResponseAsync(LessonContent content, CancellationToken ct)
    {
        var types = await _contentTypeRepository.GetAllAsync(ct);
        var typeName = types.First(t => t.Id == content.ContentTypeId).Name;

        return Result<LessonContentResponse>.Success(new LessonContentResponse(
            content.Id, content.LessonId, content.ContentTypeId, typeName,
            content.Content, content.MediaUrl, content.SortOrder));
    }
}
