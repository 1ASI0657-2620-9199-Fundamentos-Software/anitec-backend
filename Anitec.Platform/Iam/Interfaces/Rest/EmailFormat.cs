using System.Net.Mail;

namespace Anitec.Platform.Iam.Interfaces.Rest;

/// <summary>Checks that a text looks like an e-mail address. It does not prove that the mailbox exists.</summary>
public static class EmailFormat
{
    public const int MaxLength = 254;

    public static bool IsValid(string address)
    {
        return address.Length <= MaxLength
               && !address.Any(char.IsWhiteSpace)
               && MailAddress.TryCreate(address, out var parsed)
               && parsed.Address == address
               && parsed.Host.Contains('.');
    }
}
