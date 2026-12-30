namespace TicTacToang.Domain.Membership;

public enum MembershipTransactionKind { Payment, Refund }
public enum MembershipTransactionStatus { Succeeded, Refunded, Failed }

public sealed record MembershipTransaction(
    Guid Id,
    Guid PlayerId,
    decimal AmountUsd,
    MembershipTransactionKind Kind,
    MembershipTransactionStatus Status,
    string Provider,
    DateTimeOffset OccurredAt,
    string Reference);
