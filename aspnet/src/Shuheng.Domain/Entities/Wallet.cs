namespace Shuheng.Domain.Entities;

/// <summary>会员的内部预存款。余额与流水均以分存储，不参与浮点运算。</summary>
public sealed class WalletAccount
{
    public int MemberId { get; set; }
    public long BalanceCents { get; set; }
}

/// <summary>卡号是独立的公开编号，CardHash 是完整随机卡密的摘要。不得将本实体直接返回客户端。</summary>
public sealed class WalletCard
{
    public int Id { get; set; }
    public string CardHash { get; set; } = "";
    public string BatchId { get; set; } = "";
    public int Ordinal { get; set; }
    public long AmountCents { get; set; }
    public int IssuedById { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public int? RedeemedById { get; set; }
    public DateTime? RedeemedAt { get; set; }
    public int? VoidedById { get; set; }
    public DateTime? VoidedAt { get; set; }
}

/// <summary>卡密入账或事项缴费。原交易不能改写；原路退费的冲正分录保存在 FeeCase，查账时合并。</summary>
public sealed class WalletEntry
{
    public int Id { get; set; }
    public int MemberId { get; set; }
    public long AmountCents { get; set; }
    public long BalanceCents { get; set; }
    public int? CardId { get; set; }
    public int? MatterId { get; set; }
    public string? ReceiptNo { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>提交时冻结公示项目、金额、依据与收款机关；收款时补齐电子票据，不随类型或人员改名而变动。</summary>
public sealed class MatterCharge
{
    public int MatterId { get; set; }
    public string Project { get; set; } = "";
    public string Basis { get; set; } = "";
    public string Collector { get; set; } = "";
    public long AmountCents { get; set; }
    public string? ReceiptNo { get; set; }
    public string? Method { get; set; }
    public string? Payer { get; set; }
    public string? Handler { get; set; }
    public DateTime? PaidAt { get; set; }
}

/// <summary>只追加的定价版本。生效时间由服务端计算，不允许管理员回填日期绕过预告期。</summary>
public sealed class FeeNotice
{
    public int Id { get; set; }
    public int TypeId { get; set; }
    public int PublisherId { get; set; }
    public string Kind { get; set; } = "";
    public string Project { get; set; } = "";
    public string Basis { get; set; } = "";
    public string Terms { get; set; } = "";
    public long AmountCents { get; set; }
    public DateTime PublishedAt { get; set; }
    public DateTime EffectiveAt { get; set; }
}

/// <summary>减免、复核与退费分案。只有已批准的钱包退费才记录余额；线下退费必须另有凭证。</summary>
public sealed class FeeCase
{
    public int Id { get; set; }
    public int MatterId { get; set; }
    public int ApplicantId { get; set; }
    public string Kind { get; set; } = "";
    public long AmountCents { get; set; }
    public string Reason { get; set; } = "";
    public string Status { get; set; } = "Pending";
    public DateTime CreatedAt { get; set; }
    public DateTime DueAt { get; set; }
    public int? DecidedById { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string? Decision { get; set; }
    public string? Voucher { get; set; }
    public long? BalanceCents { get; set; }
}
