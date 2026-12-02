using Anitec.Platform.Notifications.Application;
using Anitec.Platform.Notifications.Application.Internal.CommandServices;
using Anitec.Platform.Notifications.Application.Internal.OutboundServices;
using Anitec.Platform.Notifications.Domain.Model.Commands;
using Anitec.Platform.Notifications.Domain.Model.Entities;
using Anitec.Platform.Notifications.Infrastructure.Persistence.EntityFrameworkCore.Repositories;
using Anitec.Platform.Shared.Infrastructure.Persistence.EntityFrameworkCore.Configuration;
using Anitec.Platform.Shared.Infrastructure.Persistence.EntityFrameworkCore.Repositories;
using Anitec.Platform.Tests.Features.StepDefinitions;
using Anitec.Platform.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Anitec.Platform.Tests.Notifications;

/// <summary>Every replica of the core runs the notifier: the rancher must still get one e-mail per alert.</summary>
public class AlertNotifierReplicaTests
{
    private readonly DbContextOptions<AppDbContext> _database = TestDb.NewOptions();
    private int _sent;

    private async Task SeedAlertAsync()
    {
        await using var db = new AppDbContext(_database);
        db.Add(new Alert(new CreateAlertCommand(AlertSourceTypes.HealthEvent, 7, 1, "Vacuna", 5,
            new DateOnly(2026, 11, 20)), DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    private AlertNotifier Replica(AppDbContext db, IEmailNotificationService email, IOwnerEmailLookup lookup)
    {
        return new AlertNotifier(new AlertRepository(db), new UnitOfWork(db), email, lookup, new ManualTimeProvider(),
            Options.Create(new NotificationsOptions()), NullLogger<AlertNotifier>.Instance);
    }

    private IEmailNotificationService CountingProvider(Func<Task>? whileSending = null)
    {
        var email = Substitute.For<IEmailNotificationService>();
        email.SendAsync(Arg.Any<AlertEmail>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            _sent++;
            if (whileSending is not null) await whileSending();
            return EmailSendResult.Sent;
        });
        return email;
    }

    private static IOwnerEmailLookup Address(Func<Task>? beforeAnswering = null)
    {
        var lookup = Substitute.For<IOwnerEmailLookup>();
        lookup.FindEmailAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            if (beforeAnswering is not null) await beforeAnswering();
            return (string?)"rancher@example.com";
        });
        return lookup;
    }

    [Fact]
    public async Task AReplicaThatReadsWhileTheOtherIsSending_DoesNotSendAgain()
    {
        await SeedAlertAsync();
        await using var first = new AppDbContext(_database);
        await using var second = new AppDbContext(_database);

        // While the first replica is in the middle of sending, the second one runs a whole pass.
        var provider = CountingProvider(() => Replica(second, CountingProvider(), Address())
            .NotifyPendingAsync(CancellationToken.None));
        await Replica(first, provider, Address()).NotifyPendingAsync(CancellationToken.None);

        Assert.Equal(1, _sent);
    }

    [Fact]
    public async Task AReplicaWithAListThatIsNoLongerCurrent_LosesTheClaim_AndDoesNotSend()
    {
        await SeedAlertAsync();
        await using var first = new AppDbContext(_database);
        await using var second = new AppDbContext(_database);

        // The second replica has already read the alert; before it claims it, the first one sends it.
        var lookupOfSecond = Address(() => Replica(first, CountingProvider(), Address())
            .NotifyPendingAsync(CancellationToken.None));
        var result = await Replica(second, CountingProvider(), lookupOfSecond)
            .NotifyPendingAsync(CancellationToken.None);

        Assert.Equal(1, _sent);
        Assert.Equal(0, result.Sent);

        await using var check = new AppDbContext(_database);
        var alert = await check.Set<Alert>().SingleAsync();
        Assert.NotNull(alert.NotifiedAt);
        Assert.Equal(1, alert.NotificationAttempts);
    }
}
