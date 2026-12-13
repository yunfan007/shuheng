// ─────────────────────────────────────────────────────────────
// 文件：QualificationRules.cs
// 说明：接单资质门槛。依纲要第八百七十三条：中单须入会满两个月且无违规记录，大单须入会满三个月且最近两个月无违规记录；小单无年限门槛。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Shuheng.Domain;

namespace Shuheng.Domain.Services;

/// <summary>接单资质的入会年限与违规记录门槛，依纲要第八百七十三条。</summary>
public static class QualificationRules
{
    /// <summary>
    /// 判断某等级资质在给定时间点是否可用。返回 null 表示通过，否则返回可直接展示给会员的中文原因。
    /// 小单不设会龄门槛；中单看“入会满两个月 + 无任何违规”，大单看“入会满三个月 + 最近两个月无违规”。
    /// 申请、审核、接单、派单四个入口都调用本方法，避免只在前端或单一环节拦截。
    /// </summary>
    /// <param name="level">申请或使用的资质等级。</param>
    /// <param name="joinedAt">会员正式入会时间；待审期不计入会龄。</param>
    /// <param name="now">判定基准时间，便于测试注入固定时钟。</param>
    /// <param name="hasAnySanction">是否存在任何已生效纪律处分。</param>
    /// <param name="hasRecentSanction">最近两个月内是否存在已生效纪律处分。</param>
    public static string? EligibilityError(QualificationLevel level, DateTime joinedAt, DateTime now,
        bool hasAnySanction, bool hasRecentSanction)
    {
        return level switch
        {
            QualificationLevel.None => "资质等级无效。",
            QualificationLevel.Small => null,
            QualificationLevel.Medium when joinedAt > now.AddMonths(-2) =>
                "中单资质须入会满两个月。",
            QualificationLevel.Medium when hasAnySanction =>
                "有违规记录者不得取得或使用中单资质。",
            QualificationLevel.Large when joinedAt > now.AddMonths(-3) =>
                "大单资质须入会满三个月。",
            QualificationLevel.Large when hasRecentSanction =>
                "最近两个月内有违规记录者不得取得或使用大单资质。",
            _ => null
        };
    }
}


