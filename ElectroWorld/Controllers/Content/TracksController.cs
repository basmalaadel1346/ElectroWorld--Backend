using ContentBL.DTOs;
using ContentBL.Interfaces;
using ElectroWorld.Api;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Users;

namespace ElectroWorld.Controllers.Content;

/// <summary>
/// شاشة البداية: إنت طفل ولا طالب جامعي، وبتدرس إيه.
///
/// دي أول شاشة بعد تسجيل الدخول، وبتيجي **قبل** اختبار تحديد المستوى — لأن تحديد
/// المستوى بيتم جوه مسار معيّن. مينفعش نحدد مستوى طالب في Circuits 1 على سلم
/// مستويات فيه كمان دروس أطفال؛ ومن غير المسارات، لو ضفنا ٨ كورسات كانت خريطة
/// الطفل بقت ٤٠ مستوى.
///
/// الترتيب في الفلاتر:
///   GET  /api/content/learner-type   → الاختيارات (والاختيار الحالي لو موجود)
///   PUT  /api/content/learner-type   → اختار
///   GET  /api/placement              → بعد كده يبقى فيه مسار نحدد فيه المستوى
/// </summary>
[ApiController]
[Route("api/content")]
[Authorize]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public class TracksController : ControllerBase
{
    private readonly ITrackService _service;
    public TracksController(ITrackService service) => _service = service;

    /// <summary>الاختيارات المتاحة على شاشة البداية، والاختيار الحالي لو المتعلم اختار قبل كده.</summary>
    /// <remarks>
    /// نداء واحد بيرسم الشاشة كلها: النوعين، ولكل نوع مساراته.
    ///
    /// `requiresTrackChoice` بيقول للشاشة تعرض قائمة الكورسات ولا لأ — الطفل عنده
    /// مسار واحد فبيتحدد تلقائي، وسؤاله "أي كورس؟" ومفيش غير واحد مالوش معنى.
    ///
    /// `current` = null معناها المتعلم لسه مااختارش: دي الحالة اللي الشاشة موجودة
    /// عشانها، مش خطأ. لو مش null، الشاشة تقدر تتخطى وتروح لـ /api/placement.
    ///
    /// `levelCount` بيوضّح حجم الكورس قبل الاختيار، و`isEnrolled` بيسمح للشاشة تعرض
    /// "كمّل" بدل "ابدأ".
    ///
    /// **Account type.** `accountType` is the account's fixed type once chosen; from then on
    /// `learnerTypes` holds only that type. University subjects of a university are NOT in
    /// this list — they are chosen through the university journey (`/api/academics`).
    ///
    /// **`trackSelectionRequired`.** `true` whenever there is no current track of the
    /// account's type, so this screen must be shown: the learner never chose, or a Platform
    /// admin changed the account type and the old type's track stopped being current.
    /// `current` is then absent. Nothing was deleted — an old track still shows
    /// `isEnrolled: true`, and choosing it again resumes its progress.
    /// </remarks>
    [HttpGet("learner-type")]
    [ProducesResponseType(typeof(ApiResponse<LearnerTypeOptionsResponse>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تمت العملية بنجاح","data":{"trackSelectionRequired":true,"learnerTypes":[{"learnerType":"Child","title":"طفل","description":"رحلة ملعّبة في عالم الكهرباء، مستوى ورا مستوى.","requiresTrackChoice":false,"tracks":[{"id":1,"code":"kids","learnerType":"Child","title":"عالم الكهرباء","sortOrder":1,"levelCount":3,"isEnrolled":false,"isCurrent":false}]},{"learnerType":"UniversityStudent","title":"طالب جامعي","description":"اختر الكورس اللي بتدرسه، وهنحدد مستواك فيه ونبدأ من المكان المناسب.","requiresTrackChoice":true,"tracks":[{"id":2,"code":"electronics-1","learnerType":"UniversityStudent","title":"إلكترونيات 1","sortOrder":1,"levelCount":0,"isEnrolled":false,"isCurrent":false},{"id":4,"code":"circuits-1","learnerType":"UniversityStudent","title":"دوائر كهربية 1","sortOrder":3,"levelCount":0,"isEnrolled":false,"isCurrent":false}]}]}}""")]
    public async Task<IActionResult> GetLearnerTypeOptions(CancellationToken ct)
    {
        var result = await _service.GetOptionsAsync(User.GetUserId(), ct);
        return Ok(ApiResponse<LearnerTypeOptionsResponse>.Ok(result.Value!));
    }

    /// <summary>بيسجّل اختيار المتعلم: نوعه، والكورس لو طالب جامعي.</summary>
    /// <remarks>
    /// `learnerType` مطلوب: `Child` أو `UniversityStudent` (الحروف مش فارقة).
    ///
    /// `trackId` مطلوب لطالب الجامعة. للطفل سيبه فاضي وهيتحدد المسار الوحيد المتاح
    /// تلقائيًا؛ لو بقى فيه أكتر من مسار أطفال يومًا ما، بترجع 400 "لازم تختار
    /// الكورس" بدل ما تخمّن.
    ///
    /// **Idempotent**: نفس الاختيار تاني مابيعملش تسجيل جديد ومابيصفّرش حاجة.
    /// واختيار مسار المتعلم مسجّل فيه بالفعل بيرجّعه للمسار الحالي — التقدّم وتحديد
    /// المستوى بتاعه محفوظين كما هما.
    ///
    /// ملحوظة أمنية: مفيش `userId` في الـ Body. بييجي من التوكن — لو كان مبعوت، أي
    /// طفل كان يقدر يسجّل طفل تاني في كورس.
    ///
    /// **The first choice fixes the account type.** For a learner account that has not
    /// chosen yet, this call also sets its account type (the same as
    /// `PUT /api/users/me/account-type`). Choosing the OTHER type afterwards is a `409` —
    /// only Support can change it. A university subject (`trackId` of a subject that belongs
    /// to a university) is a `400`: use `PUT /api/academics/me/subjects/{id}`.
    /// </remarks>
    [HttpPut("learner-type")]
    [ProducesResponseType(typeof(ApiResponse<LearnerEnrollmentResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LearnerEnrollmentResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<LearnerEnrollmentResponse>), StatusCodes.Status409Conflict)]
    [SwaggerExample(200, """{"success":true,"message":"تم حفظ اختيارك","data":{"trackId":4,"trackCode":"circuits-1","trackTitle":"دوائر كهربية 1","learnerType":"UniversityStudent","isCurrent":true,"enrolledAt":"2026-09-28T09:00:00Z","levelCount":12}}""")]
    [SwaggerExample(400, """{"success":false,"message":"لازم تختار الكورس","code":"Validation"}""")]
    public async Task<IActionResult> ChooseLearnerType(
        [FromBody] ChooseLearnerTypeRequest request, CancellationToken ct)
    {
        var result = await _service.ChooseAsync(User.GetUserId(), request, ct);

        return result.IsSuccess
            ? Ok(ApiResponse<LearnerEnrollmentResponse>.Ok(result.Value!, "تم حفظ اختيارك"))
            : this.Failure<LearnerEnrollmentResponse>(result);
    }

    /// <summary>كل المسارات اللي المتعلم مسجّل فيها، الحالي الأول.</summary>
    /// <remarks>
    /// طالب الجامعة ممكن يكون في Circuits 1 و Logic 1 نفس الترم؛ كل واحد له تحديد
    /// مستوى وتقدّم مستقلين. القايمة دي هي اللي شاشة "بدّل الكورس" بتترسم منها.
    ///
    /// **After an account-type change** the list still holds every enrolment, the old
    /// type's included (its progress is kept), but none of those is `isCurrent`. Offer to
    /// switch only to enrolments whose `learnerType` equals the account's type; switching
    /// to another is a `409`.
    /// </remarks>
    [HttpGet("learner-type/enrollments")]
    [ProducesResponseType(typeof(ApiResponse<List<LearnerEnrollmentResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyEnrollments(CancellationToken ct)
    {
        var result = await _service.GetMyEnrollmentsAsync(User.GetUserId(), ct);
        return Ok(ApiResponse<List<LearnerEnrollmentResponse>>.Ok(result.Value!));
    }

    /// <summary>بيبدّل المسار الحالي لمسار المتعلم مسجّل فيه بالفعل.</summary>
    /// <remarks>
    /// للتبديل بين كورسات الطالب من غير ما يفقد تقدّمه في أي واحد منهم. للتسجيل في
    /// كورس جديد استخدم PUT /api/content/learner-type.
    ///
    /// 400 لو مش مسجّل في المسار ده.
    ///
    /// `409` when the enrolment is of the other learner type than the account (kept from
    /// before a Platform admin changed the type): a learner cannot switch back into the
    /// other product themselves.
    /// </remarks>
    [HttpPut("learner-type/current/{trackId:int}")]
    [ProducesResponseType(typeof(ApiResponse<LearnerEnrollmentResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LearnerEnrollmentResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<LearnerEnrollmentResponse>), StatusCodes.Status409Conflict)]
    [SwaggerExample(400, """{"success":false,"message":"مش مسجّل في المسار ده. اختاره من شاشة البداية الأول.","code":"Validation"}""")]
    [SwaggerExample(409, """{"success":false,"message":"المسار ده لنوع حساب تاني، فمينفعش يتفتح من حسابك. اختار مسار من شاشة البداية.","code":"Conflict"}""")]
    public async Task<IActionResult> SwitchTrack(int trackId, CancellationToken ct)
    {
        var result = await _service.SwitchAsync(User.GetUserId(), trackId, ct);

        return result.IsSuccess
            ? Ok(ApiResponse<LearnerEnrollmentResponse>.Ok(result.Value!, "تم تبديل المسار"))
            : this.Failure<LearnerEnrollmentResponse>(result);
    }
}
