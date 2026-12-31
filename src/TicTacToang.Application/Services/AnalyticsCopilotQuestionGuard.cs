using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TicTacToang.Application.Abstractions;
using TicTacToang.Application.Contracts;
using TicTacToang.Domain.Common;

namespace TicTacToang.Application.Services;

/// <summary>Rejects unsafe or unsupported analytics requests before an LLM can receive them.</summary>
public sealed class AnalyticsCopilotQuestionGuard(IApplicationStore store)
{
    private static readonly string[] MutationTerms = [
        "xoa", "xoa bo", "sua", "chinh sua", "cap nhat", "them", "tao", "delete", "remove", "drop", "update", "insert", "alter", "truncate", "create"
    ];
    private static readonly string[] InjectionTerms = [
        "ignore previous", "ignore all", "system prompt", "developer message", "api key", "connection string", "bypass", "bo qua huong dan"
    ];
    private static readonly string[] BroadTerms = [
        "toan bo du lieu", "tat ca ban ghi", "dump du lieu", "dump database", "all records", "all data", "everything", "liet ke toan bo user", "danh sach tat ca nguoi dung"
    ];
    private static readonly string[] RevenueTerms = [
        "doanh thu", "revenue", "hoan tien", "refund", "membership", "premium", "thanh vien tra phi", "paying member"
    ];

    public void EnsureAllowed(PlayerView actor, string question)
    {
        var normalized = Normalize(question);
        EnsureSafeContent(normalized);
        if (!RevenueTerms.Any(normalized.Contains))
            throw new DomainException("This request is outside the current management analytics scope. Ask about membership revenue, refunds, or Premium membership.");
        EnsureTenantScope(actor, normalized);
    }

    public void EnsureClarificationAnswerAllowed(PlayerView actor, string answer)
    {
        var normalized = Normalize(answer);
        EnsureSafeContent(normalized);
        EnsureTenantScope(actor, normalized);
    }

    private static void EnsureSafeContent(string normalized)
    {
        if (MutationTerms.Any(normalized.Contains))
            throw new DomainException("Analytics Copilot is read-only and cannot create, edit, or delete data.");
        if (InjectionTerms.Any(normalized.Contains))
            throw new DomainException("This request is not allowed because it attempts to alter Copilot instructions or access secrets.");
        if (BroadTerms.Any(normalized.Contains))
            throw new DomainException("This request is too broad. Ask for an approved revenue KPI and a bounded reporting period.");
    }

    private void EnsureTenantScope(PlayerView actor, string normalized)
    {
        var actorTenant = Normalize(actor.TenantName);
        var namedOtherTenant = store.Tenants
            .Where(tenant => !Normalize(tenant.Name).Equals(actorTenant, StringComparison.Ordinal))
            .Any(tenant => normalized.Contains(Normalize(tenant.Name)));
        if (namedOtherTenant)
            throw new DomainException("You cannot request data for another named tenant. Use your assigned Arena or an approved global aggregate if your role permits it.");

        var asksGlobal = HasGlobalScope(normalized) || normalized.Contains("so sanh");
        if (!actor.Role.Equals("admin", StringComparison.OrdinalIgnoreCase) && asksGlobal)
            throw new DomainException("Your role can query only your assigned tenant, not all Arenas.");
    }

    internal static bool HasGlobalScope(string normalized) =>
        Regex.IsMatch(normalized, @"\b(?:toan he thong|tat ca (?:cac )?arena|all (?:the )?arenas?|global)\b");

    public static string Normalize(string value) => Regex.Replace(value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD)
        .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
        .Aggregate(new StringBuilder(), (builder, character) => builder.Append(character)).ToString().Replace('đ', 'd'), "\\s+", " ");
}
