// ─────────────────────────────────────────────────────────────
// 文件：VoteRules.cs
// 说明：表决规则。根据投票范围计算应投票人数，按门槛判断是否通过，处理弃权、法定人数不足和同票情形。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain.Services;

public sealed record VoteTally(
    bool Passed,
    bool QuorumMet,
    int Eligible,
    int Cast,
    int Approve,
    int Oppose,
    int Abstain,
    decimal Turnout,
    decimal ApproveRatio,
    string Summary);

/// <summary>
/// 计票。门槛可配置（过半／三分之二／全体一致），法定人数可配置；
/// 弃权不计入有效票，但计入投票率（纲要第十四章「议事与决议」）。
/// </summary>
public static class VoteTallyCalculator
{
    /// <summary>
    /// 计算一次表决的结果。先判法定人数，再按有效票（赞成+反对）计算门槛；弃权计入投票率但不计入有效票。
    /// </summary>
    /// <param name="eligible">应投票人数，由 VoteEligibility 按范围实时计算。</param>
    /// <param name="countsByValue">按选项值统计的票数，键为 yes/no/abstain。</param>
    /// <param name="threshold">通过门槛。</param>
    /// <param name="quorumRatio">法定人数比例；0 表示不设最低投票人数。</param>
    /// <returns>包含是否通过、法定人数、投票率、赞成率和中文结果摘要的计票快照。</returns>
    public static VoteTally Tally(
        int eligible,
        IReadOnlyDictionary<string, int> countsByValue,
        VoteThreshold threshold,
        decimal quorumRatio)
    {
        eligible = Math.Max(0, eligible);
        var approve = Math.Max(0, countsByValue.GetValueOrDefault("yes"));
        var oppose = Math.Max(0, countsByValue.GetValueOrDefault("no"));
        var abstain = Math.Max(0, countsByValue.GetValueOrDefault("abstain"));
        var cast = approve + oppose + abstain;

        var turnout = eligible <= 0 ? 0m : Math.Round((decimal)cast / eligible, 4, MidpointRounding.AwayFromZero);
        quorumRatio = Math.Clamp(quorumRatio, 0m, 1m);
        // The Charter says "过半数出席" for an assembly/election quorum.
        // 若用 Ceil(eligible * .5)，偶数选民中恰好半数也会被误算为达到法定人数，
        // 所以常见比例 0.5 必须保持“严格过半”。其他自定义比例
        // 则按配置比例向上取整。
        var required = quorumRatio <= 0m
            ? 0
            : quorumRatio == 0.5m
                ? eligible / 2 + 1
                : (int)Math.Ceiling(eligible * quorumRatio);
        var quorumMet = cast >= required;

        var valid = approve + oppose;
        var ratio = valid <= 0 ? 0m : Math.Round((decimal)approve / valid, 4, MidpointRounding.AwayFromZero);

        var passed = quorumMet && valid > 0 && threshold switch
        {
            VoteThreshold.SimpleMajority => approve > oppose,
            VoteThreshold.TwoThirds => approve * 3 >= valid * 2,
            // 弃权不等于同意。
            VoteThreshold.Unanimous => oppose == 0 && abstain == 0 && approve > 0,
            _ => approve > oppose
        };

        var summary = quorumMet
            ? $"有效票 {valid}：赞成 {approve}、反对 {oppose}、弃权 {abstain}；投票率 {turnout:P1}；" +
              $"门槛 {ThresholdName(threshold)}，{(passed ? "通过" : "未通过")}。"
            : $"投票率 {turnout:P1}，未达法定人数（须 {required} 人投票），表决无效。";

        return new VoteTally(passed, quorumMet, eligible, cast, approve, oppose, abstain, turnout, ratio, summary);
    }

    public static string ThresholdName(VoteThreshold threshold) => threshold switch
    {
        VoteThreshold.SimpleMajority => "过半数",
        VoteThreshold.TwoThirds => "三分之二",
        VoteThreshold.Unanimous => "全体一致",
        _ => "过半数"
    };
}

/// <summary>逐级审批链：由目标机关回溯至根，形成自下而上的审批顺序。</summary>
public static class ApprovalChain
{
    /// <summary>
    /// 从目标机关沿 ParentId 回溯到根，生成自下而上的审批顺序；最多回溯 64 层，防止脏数据形成环时死循环。
    /// </summary>
    /// <param name="parentByOrgUnit">机关编号到上级编号的映射；根机关的上级为 null。</param>
    /// <param name="targetOrgUnitId">发起审批的目标机关。</param>
    public static IReadOnlyList<int> Build(IReadOnlyDictionary<int, int?> parentByOrgUnit, int targetOrgUnitId)
    {
        var chain = new List<int>();
        var current = (int?)targetOrgUnitId;
        var guard = 0;

        while (current is not null && guard++ < 64)
        {
            chain.Add(current.Value);
            current = parentByOrgUnit.TryGetValue(current.Value, out var parent) ? parent : null;
        }

        // 审批自目标机关起，逐级上报；展示顺序即审批顺序。
        return chain;
    }
}

/// <summary>议事门槛与期限的默认值。均可由系统设置覆盖。</summary>
public static class GovernanceDefaults
{
    public const decimal TwoThirds = 0.6667m;
    public const int VoteDurationHours = 72;
    public const int RemovalVoteDurationHours = 168;
    public const int TicketTimeoutDays = 7;
    public const int LogRetentionMonths = 6;
    public const int BookNumberSlaWorkdays = 5;
}

