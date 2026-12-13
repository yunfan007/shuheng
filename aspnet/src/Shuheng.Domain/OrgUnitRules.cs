// ─────────────────────────────────────────────────────────────
// 文件：OrgUnitRules.cs
// 说明：机关性质扩展规则。统一判断议事/监督机构、受保护机构、可作为入会意向机关的机构，以及席位职务代码集合。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Shuheng.Domain.Entities;

namespace Shuheng.Domain;

/// <summary>机关性质与席位的统一判断，避免各控制器各写一套 Assembly 特判。</summary>
public static class OrgUnitRules
{
    /// <summary>大会、常委会、审计席是议事或独立监督机构，不是日常业务承办机关。</summary>
    public static bool IsGovernanceBody(this OrgUnitType type) =>
        type is OrgUnitType.Assembly or OrgUnitType.StandingCommittee or OrgUnitType.AuditBoard;

    /// <summary>纲要固定、不得由机关管理页任意改性质或停用的机构。</summary>
    public static bool IsProtectedBody(this OrgUnit unit) =>
        unit.Type.IsGovernanceBody() || unit.Code == "BUREAU";

    /// <summary>可作为入会意向机关：大会、常委会、审计席与中央工作局均不可由入会直接进入。</summary>
    public static bool AcceptsMembershipApplication(this OrgUnit unit) =>
        !unit.Type.IsGovernanceBody() && unit.Code != "BUREAU";

    public static string[] SeatRoleCodes(this OrgUnit unit) =>
        unit.SeatRoleCodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}


