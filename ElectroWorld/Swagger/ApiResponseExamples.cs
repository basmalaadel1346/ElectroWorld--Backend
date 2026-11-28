namespace ElectroWorld.Swagger;

/// <summary>
/// Centralized Swagger JSON examples for the shared ApiResponse envelope.
/// Keep synchronized with Program.cs (401/403), ExceptionMiddleware, and ResultResponses.
/// </summary>
public static class ApiResponseExamples
{
    public const string BadRequest =
        """{"success":false,"message":"صيغة الطلب غير صحيحة، تأكد من إرسال JSON صالح بالحقول المطلوبة","code":"Validation"}""";

    public const string Unauthorized =
        """{"success":false,"message":"غير مصرح لك بالوصول","data":null,"code":"Unauthorized"}""";

    public const string Forbidden =
        """{"success":false,"message":"ليس لديك صلاحية","data":null,"code":"Forbidden"}""";

    public const string NotFound =
        """{"success":false,"message":"العنصر المطلوب غير موجود","data":null,"code":"NotFound"}""";

    public const string Conflict =
        """{"success":false,"message":"تم تنفيذ العملية بالفعل","data":null,"code":"Conflict"}""";

    public const string Gone =
        """{"success":false,"message":"العنصر المطلوب لم يعد متاحًا","data":null,"code":"Gone"}""";

    public const string ServerError =
        """{"success":false,"message":"حدث خطأ داخلي في الخادم","data":null,"code":"ServerError"}""";
}
