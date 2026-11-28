using AIIntegration;
using AIIntegration.Routing;
using AIIntegration.Tutoring;
using Shared.Assessment.AI;
using Shared.Common.Ai;
using Shared.Content;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;
using Shared.Users;

namespace Tutoring.Tests;

/// <summary>
/// The AI routing rules, as the product states them:
///
/// * children are served by the FastAPI service and fall back to the free model (Gemini);
/// * university students never reach the FastAPI service and get free models only;
/// * a learner's own key (Pro mode) is tried first for the tasks they mapped it to, and
///   the platform route answers when it fails;
/// * children do not use their own keys unless the platform allows it.
/// </summary>
public class AiRoutingTests
{
    private static readonly Guid Learner = Guid.NewGuid();

    // ------------------------------------------------------------------ the policy

    [Fact]
    public void AUniversityRouteCannotListTheFastApiServiceOrAPaidPlatformModel()
    {
        var settings = new AiSettings();
        settings.Routing.University = ["FastApi", "Direct", "Gemini", "Nonsense"];

        var plan = AiRoutePlan.From(settings);

        Assert.Equal([AiProviders.Gemini], plan.University);
        Assert.Equal(3, plan.Problems.Count);
        Assert.Contains(plan.Problems, p => p.Contains("FastApi"));
        Assert.Contains(plan.Problems, p => p.Contains("Direct"));
        Assert.Contains(plan.Problems, p => p.Contains("Nonsense"));
    }

    [Fact]
    public void TheDefaultsAreFastApiThenGeminiForChildren_AndGeminiForUniversityStudents()
    {
        var plan = AiRoutePlan.From(new AiSettings());

        Assert.Equal([AiProviders.FastApi, AiProviders.Gemini], plan.Child);
        Assert.Equal([AiProviders.Gemini], plan.University);
        Assert.Empty(plan.Problems);
    }

    [Fact]
    public void AnEmptyRouteIsReportedAsAProblem()
    {
        var settings = new AiSettings();
        settings.Routing.University = [];

        Assert.Contains(AiRoutePlan.From(settings).Problems, p => p.Contains("no usable provider"));
    }

    // ------------------------------------------------------------------ audience

    [Fact]
    public async Task AUniversityStudentIsNeverRoutedToTheFastApiService_EvenWhenTheRequestSaysChild()
    {
        var fastApi = Tutor.Answering("fastapi");
        var gemini = Tutor.Answering("gemini");
        var client = AiRoutingTestKit.Tutor(fastApi, gemini,
            resolver: AiRoutingTestKit.Resolver(new Accounts(LearnerTypeNames.UniversityStudent)));

        using (AiCaller.Begin(Learner))
        {
            var response = await client.AskAsync(new AiTutorRequest { Audience = AiAudienceHint.ForChild });
            Assert.Equal("gemini", response.Answer);
        }

        Assert.Equal(0, fastApi.Calls);
    }

    [Fact]
    public async Task AUniversityStudentWhoseFreeModelIsDownGetsNoAnswer_NotTheFastApiService()
    {
        var fastApi = Tutor.Answering("fastapi");
        var gemini = Tutor.Throwing();
        var client = AiRoutingTestKit.Tutor(fastApi, gemini,
            resolver: AiRoutingTestKit.Resolver(new Accounts(LearnerTypeNames.UniversityStudent)));

        using (AiCaller.Begin(Learner))
            await Assert.ThrowsAsync<AiTutorServiceException>(() => client.AskAsync(new AiTutorRequest()));

        Assert.Equal(0, fastApi.Calls);
    }

    [Fact]
    public async Task AChildFallsBackToTheFreeModelWhenTheFastApiServiceIsDown()
    {
        var fastApi = Tutor.Throwing();
        var gemini = Tutor.Answering("gemini");
        var client = AiRoutingTestKit.Tutor(fastApi, gemini,
            resolver: AiRoutingTestKit.Resolver(new Accounts(LearnerTypeNames.Child)));

        using (AiCaller.Begin(Learner))
            Assert.Equal("gemini", (await client.AskAsync(new AiTutorRequest())).Answer);

        Assert.Equal(1, fastApi.Calls);
    }

    [Fact]
    public async Task WithoutAKnownCallerTheRequestsOwnAudienceDecides()
    {
        var fastApi = Tutor.Answering("fastapi");
        var gemini = Tutor.Answering("gemini");
        var client = AiRoutingTestKit.Tutor(fastApi, gemini);

        var university = new AiAudienceHint { Audience = AiAudiences.UniversityStudent };

        Assert.Equal("gemini", (await client.AskAsync(new AiTutorRequest { Audience = university })).Answer);
        Assert.Equal("fastapi", (await client.AskAsync(new AiTutorRequest())).Answer);
    }

    // ------------------------------------------------------------------ own keys

    [Fact]
    public async Task AUniversityStudentsOwnKeyIsTriedFirst_ForTheTaskTheyMappedItTo()
    {
        var own = Tutor.Answering("own key");
        var gemini = Tutor.Answering("gemini");
        var keys = new Keys(UserAiTasks.Tutor);
        var client = AiRoutingTestKit.Tutor(Tutor.Answering("fastapi"), gemini,
            resolver: AiRoutingTestKit.Resolver(new Accounts(LearnerTypeNames.UniversityStudent), keys),
            userKeyPath: own, keys: keys);

        using (AiCaller.Begin(Learner))
            Assert.Equal("own key", (await client.AskAsync(new AiTutorRequest())).Answer);

        Assert.Equal(0, gemini.Calls);
        Assert.Equal([true], keys.Outcomes);
    }

    [Fact]
    public async Task AFailingOwnKeyFallsBackToTheFreeRoute_AndTheKeyLearnsItFailed()
    {
        var own = Tutor.Throwing(new AiTutorServiceException("The UserKey path rejected the tutor request (401)."));
        var gemini = Tutor.Answering("gemini");
        var keys = new Keys(UserAiTasks.Tutor);
        var client = AiRoutingTestKit.Tutor(Tutor.Answering("fastapi"), gemini,
            resolver: AiRoutingTestKit.Resolver(new Accounts(LearnerTypeNames.UniversityStudent), keys),
            userKeyPath: own, keys: keys);

        using (AiCaller.Begin(Learner))
            Assert.Equal("gemini", (await client.AskAsync(new AiTutorRequest())).Answer);

        Assert.Equal([false], keys.Outcomes);
        Assert.Equal(["rejected"], keys.Errors);
    }

    [Fact]
    public async Task AChildsOwnKeyIsNotUsed_UnlessThePlatformAllowsIt()
    {
        var own = Tutor.Answering("own key");
        var keys = new Keys(UserAiTasks.Tutor);

        var refused = AiRoutingTestKit.Tutor(Tutor.Answering("fastapi"), Tutor.Answering("gemini"),
            resolver: AiRoutingTestKit.Resolver(new Accounts(LearnerTypeNames.Child), keys), userKeyPath: own, keys: keys);

        var allowed = AiRoutingTestKit.Tutor(Tutor.Answering("fastapi"), Tutor.Answering("gemini"),
            resolver: AiRoutingTestKit.Resolver(new Accounts(LearnerTypeNames.Child), keys, s => s.UserKeys.AllowChildAccounts = true),
            userKeyPath: own, keys: keys);

        using (AiCaller.Begin(Learner))
        {
            Assert.Equal("fastapi", (await refused.AskAsync(new AiTutorRequest())).Answer);
            Assert.Equal("own key", (await allowed.AskAsync(new AiTutorRequest())).Answer);
        }
    }

    [Fact]
    public async Task AKeyMappedToEssaysIsNotUsedForHints()
    {
        var own = Assessment.Hinting("own");
        var gemini = Assessment.Hinting("gemini");
        var keys = new Keys(UserAiTasks.EssayGrading);
        var provider = AiRoutingTestKit.Assessment(Assessment.Hinting("fastapi"), gemini,
            resolver: AiRoutingTestKit.Resolver(new Accounts(LearnerTypeNames.UniversityStudent), keys),
            userKeyPath: own, keys: keys);

        using (AiCaller.Begin(Learner))
            Assert.Equal("gemini", (await provider.RequestHintAsync(new HintRequest())).Hint);

        Assert.Equal(0, own.Calls);
    }

    [Fact]
    public async Task WithFailoverOffOnlyTheFirstPathIsEverCalled()
    {
        var fastApi = Tutor.Throwing();
        var gemini = Tutor.Answering("gemini");
        var client = AiRoutingTestKit.Tutor(fastApi, gemini, plan: AiRoutingTestKit.DefaultPlan(failover: false));

        await Assert.ThrowsAsync<AiTutorServiceException>(() => client.AskAsync(new AiTutorRequest()));
        Assert.Equal(0, gemini.Calls);
    }

    [Fact]
    public async Task AFastApiHintThatLeaksTheAnswerGoesToTheNextPath()
    {
        var fastApi = Assessment.Hinting("الإجابة هي أوم");
        var gemini = Assessment.Hinting("فكر في وحدة القياس");
        var provider = AiRoutingTestKit.Assessment(fastApi, gemini, leaks: new Leaks("أوم"));

        var hint = await provider.RequestHintAsync(new HintRequest
        {
            Question = new HintQuestion
            {
                Type = "MultipleChoice",
                Options = [new AiOption { OptionId = 1, Text = "أوم" }, new AiOption { OptionId = 2, Text = "فولت" }, new AiOption { OptionId = 3, Text = "وات" }],
                CorrectAnswer = new HintCorrectAnswer { OptionId = 1, Text = "أوم" }
            }
        });

        Assert.Equal("فكر في وحدة القياس", hint.Hint);
    }

    // ------------------------------------------------------------------ fakes

    private sealed class Accounts : ILearnerAccount
    {
        private readonly string _type;

        public Accounts(string type) => _type = type;

        public Task<string?> GetAccountTypeAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(_type);

        public Task<bool> IsLearnerAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<AccountTypeChoice> ChooseAsync(Guid userId, string accountType, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Keys : IUserAiKeyStore
    {
        private readonly string _task;

        public Keys(string task) => _task = task;

        public List<bool> Outcomes { get; } = [];

        public List<string?> Errors { get; } = [];

        public Task<UserAiKeyForTask?> GetForTaskAsync(Guid userId, string task, CancellationToken cancellationToken = default) =>
            Task.FromResult(task == _task ? new UserAiKeyForTask(7, UserAiKeyProviders.Claude, "sk-ant-test-key-1234567890", null) : null);

        public Task RecordOutcomeAsync(long keyId, bool succeeded, string? error, CancellationToken cancellationToken = default)
        {
            Outcomes.Add(succeeded);

            if (!succeeded)
                Errors.Add(error);

            return Task.CompletedTask;
        }
    }

    private sealed class Leaks : IHintLeakCheck
    {
        private readonly string _answer;

        public Leaks(string answer) => _answer = answer;

        public bool RevealsAnswer(string hint, string? correctOptionText, bool isBinaryChoice, string? otherOptionText) =>
            hint.Contains(_answer, StringComparison.Ordinal);
    }

    private sealed class Tutor : IAiTutorClient
    {
        private readonly string? _answer;
        private readonly Exception? _throws;

        private Tutor(string? answer, Exception? throws)
        {
            _answer = answer;
            _throws = throws;
        }

        public static Tutor Answering(string answer) => new(answer, null);

        public static Tutor Throwing(Exception? exception = null) => new(null, exception ?? new AiTutorServiceException("down"));

        public int Calls { get; private set; }

        public bool IsConfigured => true;

        public Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<AiTutorResponse> AskAsync(AiTutorRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return _throws is not null
                ? Task.FromException<AiTutorResponse>(_throws)
                : Task.FromResult(new AiTutorResponse { Answer = _answer!, Confidence = 0.9 });
        }

        public Task<AiConversationResponse> ContinueConversationAsync(AiConversationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AiCircuitHintResponse> GetCircuitHintsAsync(AiCircuitHintRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AiProjectHelpResponse> GetProjectHelpAsync(AiProjectHelpRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AiHomeRecommendationResponse> GetHomeRecommendationAsync(AiHomeRecommendationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AiGameRecommendationResponse> GetGameRecommendationAsync(AiGameRecommendationRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Assessment : IExternalAiProvider
    {
        private readonly string _hint;

        private Assessment(string hint) => _hint = hint;

        public static Assessment Hinting(string hint) => new(hint);

        public int Calls { get; private set; }

        public bool SupportsHints => true;

        public bool SupportsEssayEvaluation => true;

        public Task<GenerateHintsResponse> GenerateHintsAsync(GenerateHintsRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HintResponse> RequestHintAsync(HintRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new HintResponse { Status = AiResultStatuses.Ok, Hint = _hint });
        }

        public Task<EssayEvaluationResponse> EvaluateEssaysAsync(EssayEvaluationRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
