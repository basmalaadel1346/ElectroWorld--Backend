using Microsoft.Extensions.Options;

namespace UsersBL;

/// <summary>
/// Refuses to start with age settings that contradict themselves (see
/// <see cref="UsersSettings.ConfigurationErrors"/>). Registered with ValidateOnStart in
/// <see cref="UsersModule"/>: a gap between the Child and University Student ranges
/// would not fail any request — it would quietly strand every learner of those ages at
/// the account-type chooser — so it has to fail the deployment instead.
/// </summary>
public sealed class UsersSettingsValidator : IValidateOptions<UsersSettings>
{
    public ValidateOptionsResult Validate(string? name, UsersSettings options)
    {
        var errors = options.ConfigurationErrors();

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
