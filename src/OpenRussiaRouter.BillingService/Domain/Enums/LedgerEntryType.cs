namespace OpenRussiaRouter.BillingService.Domain.Enums;

public enum LedgerEntryType
{
    VirtualTopUp = 0,
    UsageCharge = 1,
    Correction = 2,
    ExternalTopUp = 3,
    Promo1 = 4,
    FirstTopUpBonus = 5,
    TelegramChannelBonus = 6
}

