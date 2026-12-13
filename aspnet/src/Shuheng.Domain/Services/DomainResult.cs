// ─────────────────────────────────────────────────────────────
// 文件：DomainResult.cs
// 说明：领域规则返回值。用 Ok/Error 表达可预期的业务校验结果，避免领域层直接依赖 ASP.NET 或抛异常。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain.Services;

/// <summary>领域操作结果。失败时带错误码，便于 API 输出稳定错误。</summary>
public readonly record struct DomainResult(bool Ok, string? Error = null)
{
    public static DomainResult Success() => new(true);
    public static DomainResult Fail(string error) => new(false, error);
}

/// <summary>带返回值的领域结果；失败时 Value 为默认值，调用方应先看 Ok 再取值。</summary>
public readonly record struct DomainResult<T>(bool Ok, T? Value, string? Error)
{
    public static DomainResult<T> Success(T value) => new(true, value, null);
    public static DomainResult<T> Fail(string error) => new(false, default, error);
}


