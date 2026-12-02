using Anitec.Platform.Notifications.Application.Internal.OutboundServices;
using Anitec.Platform.Notifications.Domain.Model.Entities;
using Anitec.Platform.Notifications.Domain.Repositories;
using Anitec.Platform.Shared.Domain.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Anitec.Platform.Notifications.Application.Internal.CommandServices;

/// <summary>What one pass of the notifier did.</summary>
/// <param name="Sent">E-mails that the provider accepted.</param>
/// <param name="Failed">E-mails that failed and spent an attempt.</param>
/// <param name="WithoutAddress">Alerts whose owner has no e-mail address yet; they stay waiting.</param>
/// <param name="Skipped">Alerts left for a later pass: no provider configured, or the provider asked to slow down.</param>
public record AlertNotificationResult(int Sent, int Failed, int WithoutAddress, int Skipped);

public interface IAlertNotifier
{
    Task<AlertNotificationResult> NotifyPendingAsync(CancellationToken cancellationToken);
}

/// <summary>
///     Sends the e-mail of the alerts that were not notified yet. The e-mail is an extra channel over the alert, never
///     the source of truth (4.3.5.4): an alert exists and can be listed whether or not its e-mail is sent. A failure
///     leaves the alert as it is; the next pass tries again, up to <see cref="MaxAttempts" /> times so that a
///     rejected address does not make the notifier insist forever. Only a real try spends an attempt: an owner without
///     an address (who may register one later), a missing key and a provider that asks to slow down do not.
/// </summary>
public class AlertNotifier(
    IAlertRepository repository,
    IUnitOfWork unitOfWork,
    IEmailNotificationService email,
    IOwnerEmailLookup emails,
    TimeProvider clock,
    IOptions<NotificationsOptions> options,
    ILogger<AlertNotifier> logger) : IAlertNotifier
{
    public const int MaxAttempts = 3;

    /// <summary>How many waiting alerts one pass looks at. The ones without an address stay waiting, so it is generous.</summary>
    private const int BatchSize = 500;

    /// <summary>How many e-mails one pass tries at most.</summary>
    private const int MaxSendsPerPass = 50;

    public async Task<AlertNotificationResult> NotifyPendingAsync(CancellationToken cancellationToken)
    {
        var sent = 0;
        var failed = 0;
        var withoutAddress = 0;
        var skipped = 0;
        var tried = 0;
        var addresses = new Dictionary<int, string?>();

        foreach (var alert in await repository.ListToNotifyAsync(MaxAttempts, BatchSize, cancellationToken))
        {
            if (!addresses.TryGetValue(alert.OwnerId, out var address))
            {
                address = await emails.FindEmailAsync(alert.OwnerId, cancellationToken);
                addresses[alert.OwnerId] = address;
            }

            if (string.IsNullOrWhiteSpace(address))
            {
                // Nobody to write to yet. No attempt is spent: the e-mail goes out when the owner registers one.
                withoutAddress++;
                continue;
            }

            if (tried >= MaxSendsPerPass) break;

            // Claim the alert before sending: every replica runs this pass, and the rancher must get one e-mail.
            if (!await TryClaimAsync(alert, cancellationToken)) continue;
            tried++;

            var result = await email.SendAsync(Compose(alert, address, options.Value), cancellationToken);
            switch (result.Status)
            {
                case EmailSendStatus.Sent:
                    sent++;
                    continue;
                case EmailSendStatus.Failed:
                    alert.MarkNotificationFailed();
                    failed++;
                    logger.LogWarning(
                        "The e-mail of alert {AlertId} was not sent (attempt {Attempt} of {Max}): {Reason}",
                        alert.Id, alert.NotificationAttempts, MaxAttempts, result.Reason);
                    break;
                default:
                    // No provider, or it asks to slow down: nothing was really tried, so no attempt is spent.
                    alert.ReleaseNotificationClaim();
                    skipped++;
                    break;
            }

            repository.Update(alert);
            await unitOfWork.CompleteAsync(cancellationToken);

            if (result.Status == EmailSendStatus.Throttled)
            {
                // The provider asks to slow down: stop here, the rest goes in the next pass.
                logger.LogWarning("The e-mail provider asked to slow down; the remaining alerts wait for the next pass");
                break;
            }
        }

        if (withoutAddress > 0)
            logger.LogInformation("{Count} alerts wait for an e-mail address; they are listed in the API", withoutAddress);

        return new AlertNotificationResult(sent, failed, withoutAddress, skipped);
    }

    private async Task<bool> TryClaimAsync(Alert alert, CancellationToken cancellationToken)
    {
        alert.ClaimNotification(clock.GetUtcNow().UtcDateTime);
        repository.Update(alert);
        try
        {
            await unitOfWork.CompleteAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            // The other replica (or the rancher) changed the alert since it was read: leave it to them.
            repository.Detach(alert);
            return false;
        }
    }

    private static AlertEmail Compose(Alert alert, string address, NotificationsOptions options)
    {
        var what = alert.SourceType == AlertSourceTypes.HealthEvent ? "Seguimiento sanitario" : "Actividad";
        var subject = $"AniTec: {what} pendiente - {alert.Title}";
        var body = $"""
                    Hola,

                    {what} "{alert.Title}" vence el {alert.DueDate:dd/MM/yyyy} y todavía nadie lo confirmó.

                    Ingresa a AniTec para confirmarlo, posponerlo con un motivo o cerrarlo.{(string.IsNullOrWhiteSpace(options.AppUrl) ? string.Empty : $"\n{options.AppUrl.TrimEnd('/')}/")}

                    AniTec
                    """;
        return new AlertEmail(address, subject, body);
    }
}
