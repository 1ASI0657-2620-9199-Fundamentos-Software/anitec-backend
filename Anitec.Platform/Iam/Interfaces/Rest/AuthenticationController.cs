using System.Net.Mime;
using Anitec.Platform.Iam.Application.CommandServices;
using Anitec.Platform.Iam.Application.QueryServices;
using Anitec.Platform.Iam.Domain.Model.Queries;
using Anitec.Platform.Profiles.Interfaces.Acl;
using Anitec.Platform.Iam.Infrastructure.Pipeline.Middleware.Attributes;
using Anitec.Platform.Iam.Interfaces.Rest.Resources;
using Anitec.Platform.Iam.Interfaces.Rest.Transform;
using Anitec.Platform.Iam.Resources;
using Anitec.Platform.Resources.Errors;
using Anitec.Platform.Shared.Interfaces.Rest.ProblemDetails;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Swashbuckle.AspNetCore.Annotations;
// For IamError enum
// Corrected using directive
// For ProblemDetailsFactory

namespace Anitec.Platform.Iam.Interfaces.Rest;

[Authorize]
[ApiController]
[Route("api/v1/[controller]")]
[Produces(MediaTypeNames.Application.Json)]
[SwaggerTag("Available Authentication endpoints")]
public class AuthenticationController(
    IUserCommandService userCommandService,
    IStringLocalizer<ErrorMessages> errorLocalizer, // Renamed for clarity
    IStringLocalizer<IamMessages> iamLocalizer, // Inject IamMessages localizer
    ProblemDetailsFactory problemDetailsFactory, // Inject ProblemDetailsFactory
    IUserQueryService userQueryService,
    IProfilesContextFacade profiles,
    ILogger<AuthenticationController> logger)
    : ControllerBase
{
    /**
     * <summary>
     *     Sign in endpoint. It allows authenticating a user
     * </summary>
     * <param name="signInResource">The sign-in resource containing username and password.</param>
     * <param name="cancellationToken">The cancellation token.</param>
     * <returns>The authenticated user resource, including a JWT token</returns>
     */
    [HttpPost("sign-in")]
    [AllowAnonymous]
    [SwaggerOperation(
        Summary = "Sign in",
        Description = "Sign in a user",
        OperationId = "SignIn")]
    [SwaggerResponse(StatusCodes.Status200OK, "The user was authenticated", typeof(AuthenticatedUserResource))]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "Invalid username or password")]
    public async Task<IActionResult> SignIn([FromBody] SignInResource signInResource,
        CancellationToken cancellationToken)
    {
        var signInCommand = SignInCommandFromResourceAssembler.ToCommandFromResource(signInResource);
        var result = await userCommandService.Handle(signInCommand, cancellationToken);

        return IamActionResultAssembler.ToActionResultFromSignInResult(
            this,
            result,
            errorLocalizer,
            problemDetailsFactory,
            userAndToken =>
                Ok(AuthenticatedUserResourceFromEntityAssembler.ToResourceFromEntity(userAndToken.user,
                    userAndToken.token))
        );
    }

    /**
     * <summary>
     *     Sign up endpoint. It allows creating a new user
     * </summary>
     * <param name="signUpResource">The sign-up resource containing username and password.</param>
     * <param name="cancellationToken">The cancellation token.</param>
     * <returns>A confirmation message on successful creation.</returns>
     */
    [HttpPost("sign-up")]
    [AllowAnonymous]
    [SwaggerOperation(
        Summary = "Sign-up",
        Description = "Sign up a new user",
        OperationId = "SignUp")]
    [SwaggerResponse(StatusCodes.Status200OK, "The user was created successfully")]
    [SwaggerResponse(StatusCodes.Status400BadRequest, "The user was not created")]
    public async Task<IActionResult> SignUp([FromBody] SignUpResource signUpResource,
        CancellationToken cancellationToken)
    {
        // The address is checked before the user is created, so a mistake does not leave an account without it.
        var email = signUpResource.Email?.Trim();
        if (!string.IsNullOrEmpty(email) && !EmailFormat.IsValid(email))
            return BadRequest(new { message = "The e-mail address is not valid." });

        var signUpCommand = SignUpCommandFromResourceAssembler.ToCommandFromResource(signUpResource);
        var result = await userCommandService.Handle(signUpCommand, cancellationToken);

        if (result.IsSuccess && !string.IsNullOrEmpty(email))
            await SaveContactEmailAsync(signUpCommand.Username, email, cancellationToken);

        return IamActionResultAssembler.ToActionResultFromSignUpResult(
            this,
            result,
            errorLocalizer,
            problemDetailsFactory,
            () => Ok(new { message = iamLocalizer["UserCreatedSuccessfully"] })
        );
    }

    /// <summary>
    ///     Stores the address in the profile of the new user (the Profiles context owns it). A failure is logged and
    ///     does not undo the registration: the account works and only the e-mail notices would be missing.
    /// </summary>
    private async Task SaveContactEmailAsync(string username, string email, CancellationToken cancellationToken)
    {
        var user = await userQueryService.Handle(new GetUserByUsernameQuery(username), cancellationToken);
        if (user is null) return;

        if (await profiles.CreateContactProfile(user.Id, user.FullName, email, cancellationToken) == 0)
            logger.LogWarning("The contact e-mail of user {UserId} could not be saved", user.Id);
    }
}
