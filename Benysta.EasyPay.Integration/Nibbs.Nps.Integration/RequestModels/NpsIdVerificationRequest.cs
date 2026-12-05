using System.ComponentModel.DataAnnotations;

namespace Nibbs.Nps.Integration.RequestModels;

/// <summary>Input for building an acmt.023 name enquiry.</summary>
public class NpsIdVerificationRequest
{
    public string MessageId { get; set; }

    /// <summary>NPS member id of the institution holding the account.</summary>
    [Required]
    public string AccountAgentId { get; set; } = string.Empty;

    /// <summary>The 10-digit account number to verify.</summary>
    [Required]
    public string AccountNumber { get; set; } = string.Empty;

    /// <summary>
    /// Name of the party to be verified (Vrfctn/PtyAndAcctId/Pty/Nm). The NPS guide marks it
    /// mandatory, so a request without it is rejected before anything is sent.
    /// </summary>
    [Required]
    public string PartyName { get; set; }
}
