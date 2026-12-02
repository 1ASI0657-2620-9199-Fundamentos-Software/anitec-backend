using Anitec.Platform.Iam.Application.CommandServices;
using Anitec.Platform.Iam.Application.QueryServices;
using Anitec.Platform.Iam.Domain.Model.Aggregates;
using Anitec.Platform.Iam.Domain.Model.Commands;
using Anitec.Platform.Iam.Domain.Model.Queries;
using Anitec.Platform.Iam.Interfaces.Rest;
using Anitec.Platform.Iam.Interfaces.Rest.Resources;
using Anitec.Platform.Iam.Resources;
using Anitec.Platform.Profiles.Application.Acl;
using Anitec.Platform.Profiles.Application.CommandServices;
using Anitec.Platform.Profiles.Application.QueryServices;
using Anitec.Platform.Profiles.Domain.Model.Aggregates;
using Anitec.Platform.Profiles.Domain.Model.Commands;
using Anitec.Platform.Profiles.Interfaces.Acl;
using Anitec.Platform.Resources.Errors;
using Anitec.Platform.Shared.Application.Model;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Anitec.Platform.Tests.Iam;

/// <summary>The optional e-mail of the registration: it is where the notices about due dates are sent.</summary>
public class SignUpEmailTests
{
    private readonly IUserCommandService _users = Substitute.For<IUserCommandService>();
    private readonly IUserQueryService _queries = Substitute.For<IUserQueryService>();
    private readonly IProfilesContextFacade _profiles = Substitute.For<IProfilesContextFacade>();

    public SignUpEmailTests()
    {
        _users.Handle(Arg.Any<SignUpCommand>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
        _queries.Handle(Arg.Any<GetUserByUsernameQuery>(), Arg.Any<CancellationToken>())
            .Returns(new User("ana", "hash", "Ana María Torres", "Rancher"));
        _profiles.CreateContactProfile(default, default!, default!, default).ReturnsForAnyArgs(1);
    }

    private AuthenticationController Controller()
    {
        return new AuthenticationController(_users, Substitute.For<IStringLocalizer<ErrorMessages>>(),
            Substitute.For<IStringLocalizer<IamMessages>>(), null!, _queries, _profiles,
            NullLogger<AuthenticationController>.Instance);
    }

    [Fact]
    public async Task WithAnEmail_TheProfileOfTheNewUserIsCreatedWithIt()
    {
        var response = await Controller().SignUp(
            new SignUpResource("ana", "secret123", "Ana María Torres", "Rancher", "  ana@example.com  "),
            CancellationToken.None);

        Assert.IsType<OkObjectResult>(response);
        await _profiles.Received(1).CreateContactProfile(Arg.Any<int>(), "Ana María Torres", "ana@example.com",
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task WithoutAnEmail_NoProfileIsCreated(string? email)
    {
        var response = await Controller().SignUp(
            new SignUpResource("ana", "secret123", "Ana", "Rancher", email), CancellationToken.None);

        Assert.IsType<OkObjectResult>(response);
        await _profiles.DidNotReceiveWithAnyArgs().CreateContactProfile(default, default!, default!, default);
    }

    [Theory]
    [InlineData("no-arroba")]
    [InlineData("ana@localhost")]
    [InlineData("ana @example.com")]
    [InlineData("Ana <ana@example.com>")]
    public async Task WithAnInvalidEmail_TheRegistrationIsRefused_AndNoUserIsCreated(string email)
    {
        var response = await Controller().SignUp(
            new SignUpResource("ana", "secret123", "Ana", "Rancher", email), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(response);
        await _users.DidNotReceiveWithAnyArgs().Handle(default(SignUpCommand)!, default);
    }

    [Fact]
    public async Task WhenTheProfileCannotBeSaved_TheRegistrationStillSucceeds()
    {
        _profiles.CreateContactProfile(default, default!, default!, default).ReturnsForAnyArgs(0);

        var response = await Controller().SignUp(
            new SignUpResource("ana", "secret123", "Ana", "Rancher", "ana@example.com"), CancellationToken.None);

        Assert.IsType<OkObjectResult>(response);
    }

    [Fact]
    public async Task TheContactProfile_BelongsToTheUser_AndSplitsTheName()
    {
        var commands = Substitute.For<IProfileCommandService>();
        CreateProfileCommand? received = null;
        commands.Handle(Arg.Any<CreateProfileCommand>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            received = call.Arg<CreateProfileCommand>();
            return Result<Profile>.Success(new Profile(received));
        });
        var facade = new ProfilesContextFacade(commands, Substitute.For<IProfileQueryService>());

        await facade.CreateContactProfile(42, "  Ana María Torres ", "ana@example.com", CancellationToken.None);

        Assert.NotNull(received);
        Assert.Equal(42, received.OwnerId);
        Assert.Equal("Ana", received.FirstName);
        Assert.Equal("María Torres", received.LastName);
        Assert.Equal("ana@example.com", received.Email);
    }
}
