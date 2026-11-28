namespace ContentBL.DTOs;

/// <summary>مسار متاح للاختيار على شاشة البداية.</summary>
public record TrackResponse(
    int Id,
    string Code,
    string LearnerType,
    string Title,
    string? Description,
    int SortOrder,
    int LevelCount,
    bool IsEnrolled,
    bool IsCurrent);

/// <summary>
/// شاشة البداية: الطفل بيختار نوعه، وطالب الجامعة بيختار كمان الكورس.
///
/// بترجّع الاختيار الحالي (لو موجود) وكل الاختيارات المتاحة في نداء واحد، عشان
/// الشاشة تترسم كاملة من غير نداءين.
/// </summary>
/// <param name="AccountType">
/// The account's fixed type (Child | UniversityStudent), or null while not chosen. Once
/// set, <see cref="LearnerTypes"/> holds only that type: the choice is made once.
/// </param>
/// <param name="TrackSelectionRequired">
/// True when there is no current track of the account's type, so the app must show
/// this screen: the learner never chose, or a Platform admin changed the account type
/// and the old type's track stopped being current. <see cref="Current"/> is then null.
/// Nothing was deleted — an old track shows <c>isEnrolled: true</c> and choosing it
/// again resumes it.
/// </param>
public record LearnerTypeOptionsResponse(
    LearnerEnrollmentResponse? Current,
    List<LearnerTypeOptionResponse> LearnerTypes,
    string? AccountType,
    bool TrackSelectionRequired);

/// <param name="LearnerType">Child | UniversityStudent</param>
/// <param name="Title">اسم النوع للعرض</param>
/// <param name="Description">جملة توضّح النوع للطفل أو للطالب</param>
/// <param name="RequiresTrackChoice">
/// الطفل عنده مسار واحد فبيتحدد تلقائي؛ طالب الجامعة لازم يختار كورس، فالشاشة
/// بتعرض له قائمة <see cref="Tracks"/>.
/// </param>
public record LearnerTypeOptionResponse(
    string LearnerType,
    string Title,
    string Description,
    bool RequiresTrackChoice,
    List<TrackResponse> Tracks);

/// <summary>تسجيل المتعلم في مسار.</summary>
public record LearnerEnrollmentResponse(
    int TrackId,
    string TrackCode,
    string TrackTitle,
    string LearnerType,
    bool IsCurrent,
    DateTime EnrolledAt,
    int LevelCount);

/// <summary>
/// الاختيار اللي شاشة البداية بتبعته.
///
/// ملحوظة أمنية: الـ UserId مابيتبعتش - بييجي من التوكن. لو كان في الـ Body،
/// أي طفل كان يقدر يسجّل طفل تاني في كورس.
/// </summary>
/// <param name="LearnerType">Child أو UniversityStudent (الحروف الكبيرة والصغيرة مش فارقة).</param>
/// <param name="TrackId">
/// الكورس. مطلوب لطالب الجامعة؛ للطفل يتسيب فاضي وبيتحدد المسار الوحيد المتاح
/// تلقائيًا - سؤال الطفل "أي كورس؟" ومفيش غير واحد مالوش معنى.
/// </param>
public record ChooseLearnerTypeRequest(string LearnerType, int? TrackId);
