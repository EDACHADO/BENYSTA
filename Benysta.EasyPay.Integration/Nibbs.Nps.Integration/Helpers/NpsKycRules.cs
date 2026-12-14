using Nibbs.Nps.Integration.Constants;
using Nibbs.Nps.Integration.Messages.Common;

namespace Nibbs.Nps.Integration.Helpers;

/// <summary>
/// The "Important Validation" rules of the NPS Test Case and Validation guide for the
/// supplementary KYC block (DebtorInfo / CreditorInfo):
/// IdType is BVN, NIN, JTBTIN, FIRSTIN or RC Number; a NIN account must be tier 1;
/// a JTBTIN, FIRSTIN or RC Number account must be designated corporate.
/// </summary>
public static class NpsKycRules
{
    private static readonly string[] IdTypes =
        [NpsIdType.Bvn, NpsIdType.Nin, NpsIdType.JtbTin, NpsIdType.FirsTin, NpsIdType.RcNumber];

    private static readonly string[] CorporateIdTypes =
        [NpsIdType.JtbTin, NpsIdType.FirsTin, NpsIdType.RcNumber];

    /// <summary>
    /// Throws <see cref="ArgumentException"/> when <paramref name="info"/> is missing a
    /// mandatory field or breaks one of the guide's IdType rules.
    /// </summary>
    public static void Validate(PartyVerificationInfo info, string paramName)
    {
        if (info is null)
            throw new ArgumentException("The KYC block (AccountDesignation, IdType, IdValue, AccountTier) is mandatory.", paramName);

        ArgumentException.ThrowIfNullOrWhiteSpace(info.AccountDesignation, $"{paramName}.{nameof(info.AccountDesignation)}");
        ArgumentException.ThrowIfNullOrWhiteSpace(info.IdType, $"{paramName}.{nameof(info.IdType)}");
        ArgumentException.ThrowIfNullOrWhiteSpace(info.IdValue, $"{paramName}.{nameof(info.IdValue)}");
        ArgumentException.ThrowIfNullOrWhiteSpace(info.AccountTier, $"{paramName}.{nameof(info.AccountTier)}");

        var idType = info.IdType.Trim();
        if (!IdTypes.Any(t => string.Equals(t, idType, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(
                $"IdType '{info.IdType}' is not one of {string.Join(", ", IdTypes)}.", paramName);

        if (string.Equals(idType, NpsIdType.Nin, StringComparison.OrdinalIgnoreCase) &&
            info.AccountTier.Trim() != "1")
            throw new ArgumentException("An account identified by NIN must be AccountTier 1.", paramName);

        if (CorporateIdTypes.Any(t => string.Equals(t, idType, StringComparison.OrdinalIgnoreCase)) &&
            info.AccountDesignation.Trim() != AccountDesignation.Corporate)
            throw new ArgumentException(
                $"An account identified by {info.IdType} must have the corporate AccountDesignation ({AccountDesignation.Corporate}).",
                paramName);
    }
}
