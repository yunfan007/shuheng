// ─────────────────────────────────────────────────────────────
// 文件：JudicialRules.cs
// 说明：司法程序分级、审判组织、量刑幅度与期限的纯规则。控制器只负责取数与编排。
// 维护：规则变更须同时更新 PHP 版对应服务与手册中的程序说明。
// ─────────────────────────────────────────────────────────────

using Shuheng.Domain.Entities;

namespace Shuheng.Domain.Services;

/// <summary>司法程序分级与审判组织规则。</summary>
public static class JudicialRules
{
    /// <summary>依可能判处之处罚确定程序级别。</summary>
    public static JudicialProcedureLevel DetermineLevel(
        SanctionType proposed, decimal fine, int suspensionDays, bool confiscation)
    {
        if (proposed is SanctionType.Expulsion or SanctionType.Confiscation || confiscation)
            return JudicialProcedureLevel.Complex;
        if (proposed == SanctionType.Warning ||
            (proposed == SanctionType.Fine && fine <= 50m) ||
            (proposed == SanctionType.Suspension && suspensionDays is > 0 and <= 5))
            return JudicialProcedureLevel.Simple;
        return JudicialProcedureLevel.Normal;
    }

    /// <summary>审判小组人数是否与程序级别相符。复杂程序须三人审判小组并另设会员裁决团。</summary>
    public static bool IsPanelSizeValid(JudicialProcedureLevel level, int size) => level switch
    {
        JudicialProcedureLevel.Simple => size is 1 or 3,
        JudicialProcedureLevel.Normal => size is 1 or 2 or 3,
        JudicialProcedureLevel.Complex => size == 3,
        _ => false
    };

    /// <summary>审判小组表决门槛：一人独任、二人全票、三人三分之二。</summary>
    public static bool PanelPassed(int size, int guiltyVotes)
    {
        if (size <= 1) return guiltyVotes >= 1;
        if (size == 2) return guiltyVotes == 2;
        return guiltyVotes * 3 >= size * 2;
    }

    /// <summary>会员裁决团人数：通常五人，重大或当事人请求七人。</summary>
    public static bool IsJurySizeValid(int size) => size is 5 or 7;

    /// <summary>上诉期：审判书公示后二十四小时内未明确拒绝上诉者，视为上诉。</summary>
    public static DateTime AppealDeadline(DateTime publishedAt) => publishedAt.AddHours(24);

    /// <summary>申诉期限：决定送达后十五日。</summary>
    public static DateTime AppealDeadlineFromService(DateTime servedAt) => servedAt.AddDays(15);

    /// <summary>调查期限：立案后三十日，可延长十五日。</summary>
    public static DateTime InvestigationDeadline(DateTime acceptedAt) => acceptedAt.AddDays(30);

    /// <summary>简单程序审结：立案后三日。</summary>
    public static DateTime SimpleTrialDeadline(DateTime acceptedAt) => acceptedAt.AddDays(3);

    /// <summary>一般程序审结：立案后十日，可延长五日。</summary>
    public static DateTime NormalTrialDeadline(DateTime acceptedAt) => acceptedAt.AddDays(10);

    /// <summary>复杂程序审结：立案后十五日，可延长十五日。</summary>
    public static DateTime ComplexTrialDeadline(DateTime acceptedAt) => acceptedAt.AddDays(15);

    /// <summary>按程序级别给出审结期限。</summary>
    public static DateTime TrialDeadline(JudicialProcedureLevel level, DateTime acceptedAt) => level switch
    {
        JudicialProcedureLevel.Simple => SimpleTrialDeadline(acceptedAt),
        JudicialProcedureLevel.Complex => ComplexTrialDeadline(acceptedAt),
        _ => NormalTrialDeadline(acceptedAt)
    };

    /// <summary>裁量幅度是否在罪名目录允许范围内。</summary>
    public static bool IsWithinOffense(OffenseDefinition offense, SanctionType sanction,
        decimal fine, int suspensionDays)
    {
        if (!offense.IsActive) return false;
        if (sanction == SanctionType.None || sanction == SanctionType.Warning)
            return sanction >= offense.MinSanction && sanction <= offense.MaxSanction;
        if (sanction == SanctionType.Fine && offense.FineMax > 0)
            return fine >= offense.FineMin && fine <= offense.FineMax;
        if (sanction == SanctionType.Suspension && offense.SuspensionMaxDays > 0)
            return suspensionDays >= offense.SuspensionMinDays && suspensionDays <= offense.SuspensionMaxDays;
        if (sanction == SanctionType.Confiscation) return offense.AllowsConfiscation;
        if (sanction is SanctionType.Expulsion or SanctionType.ExpulsionSuspended)
            return offense.AllowsExpulsion;
        if (sanction == SanctionType.UnwelcomeList) return offense.AllowsUnwelcomeList;
        return true;
    }

    /// <summary>
    /// 量刑区间。从重、从轻、减轻按纲要第二十七章的比例调整；输出仅作裁量参考，最终由审判组织决定。
    /// </summary>
    public static (decimal FineMin, decimal FineMax, int SuspensionMin, int SuspensionMax) Suggest(
        OffenseDefinition offense, bool aggravating, bool mitigating, bool reduce)
    {
        var fineMin = offense.FineMin;
        var fineMax = offense.FineMax;
        var suspensionMin = offense.SuspensionMinDays;
        var suspensionMax = offense.SuspensionMaxDays;

        if (aggravating)
        {
            fineMax *= 1.5m;
            suspensionMax = (int)Math.Ceiling(suspensionMax * 4m / 3m);
        }
        if (mitigating)
        {
            fineMin *= 0.5m;
            suspensionMin = (int)Math.Floor(suspensionMin * 2m / 3m);
        }
        if (reduce)
        {
            fineMin *= 0.5m;
            fineMax *= 0.5m;
            suspensionMin = Math.Max(1, suspensionMin / 2);
            suspensionMax = Math.Max(1, suspensionMax / 2);
        }

        return (Math.Max(0m, fineMin), Math.Max(0m, fineMax),
            Math.Max(0, suspensionMin), Math.Max(0, suspensionMax));
    }

    /// <summary>前科保存期：警告一年；罚款、停职、没收、剥夺权利二年；开除永久。</summary>
    public static int RecordRetentionYears(SanctionType sanction) => sanction switch
    {
        SanctionType.Warning => 1,
        SanctionType.Expulsion or SanctionType.ExpulsionSuspended => 0,
        _ => 2
    };
}
