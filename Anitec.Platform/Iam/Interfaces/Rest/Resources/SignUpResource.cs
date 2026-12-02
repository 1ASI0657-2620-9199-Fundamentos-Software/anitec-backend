namespace Anitec.Platform.Iam.Interfaces.Rest.Resources;

/// <param name="Email">
///     Optional. When it is sent, the profile of the new user is created with it, so the alerts about due dates can be
///     e-mailed. It is not used to sign in.
/// </param>
public record SignUpResource(
    string Username,
    string Password,
    string FullName = "",
    string Role = "Rancher",
    string? Email = null);
