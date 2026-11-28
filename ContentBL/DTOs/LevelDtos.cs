namespace ContentBL.DTOs;

/// <param name="TrackId">The subject (track) the level belongs to.</param>
/// <param name="IsArchived">Archived: hidden from learners who have not started it. Admin views only.</param>
/// <param name="LearnerCount">Learners with progress in it. Admin views only.</param>
public record LevelResponse(
    int Id, string Title, string? Description, int Order,
    int? TrackId = null, bool? IsArchived = null, int? LearnerCount = null);

// مفيش Order هنا - السيرفر هو اللي بيحددها تلقائي (آخر ترتيب في نفس المسار + 1)
// TrackId: المادة (أو مسار الأطفال) اللي الشابتر تابع لها. لو اتساب فاضي بيروح لمسار
// الأطفال - نفس سلوك الإصدارات القديمة - وده متاح لأدمن المنصة بس.
public record CreateLevelRequest(string Title, string? Description, int? TrackId = null);

// مفيش Order هنا برضو - التعديل بيغيّر البيانات بس، الترتيب ثابت لحد ما يتغيّر بـ Swap
public record UpdateLevelRequest(string Title, string? Description);

public record SwapLevelsOrderRequest(int FirstLevelId, int SecondLevelId);

/// <summary>
/// الترتيب الجديد للمستويات: قايمة الـ IDs من الأول للآخر. بديل
/// SwapLevelsOrderRequest لأنه Idempotent - بعته عشر مرات نفس النتيجة.
///
/// لو كل الـ IDs من مسار واحد، الترتيب بيتطبق جوه المسار ده بس ولازم القايمة تغطي
/// مستوياته كلها. قايمة مخلوطة من أكتر من مسار (السلوك القديم) لأدمن المنصة بس.
/// </summary>
public record ReorderLevelsRequest(List<int> OrderedIds);

/// <summary>PATCH /levels/{id}/archive.</summary>
public record SetArchivedRequest(bool IsArchived);
