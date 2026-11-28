namespace ContentBL.DTOs;

public record LessonContentResponse(
    int Id, int LessonId, int ContentTypeId, string ContentTypeName,
    string? Content, string? MediaUrl, int SortOrder);

public record CreateLessonContentRequest(int ContentTypeId, string? Content, string? MediaUrl);

public record UpdateLessonContentRequest(int ContentTypeId, string? Content, string? MediaUrl);

public record SwapLessonContentsOrderRequest(int FirstContentId, int SecondContentId);

public record ReorderLessonContentsRequest(List<int> OrderedIds);
