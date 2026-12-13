// ─────────────────────────────────────────────────────────────
// 文件：ExamRules.cs
// 说明：考试规则。负责补考间隔、准考证号、证书编号、客观题评分（单选/多选/判断）与及格线计算，供考试控制器和测试复用。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Shuheng.Domain.Entities;

namespace Shuheng.Domain.Services;

public sealed record ScoredAnswer(int QuestionId, decimal Awarded, decimal Max, bool NeedsManual, string? Note);

public sealed record ExamScoreResult(
    decimal ObjectiveScore,
    int ManualPending,
    IReadOnlyList<ScoredAnswer> Details);

/// <summary>
/// 考试评分。客观题据标准答案判分，不另立尺度；多选错选不得分、漏选按比例；
/// 简答题留待人工评阅（纲要第一百七十六、一百七十七条）。
/// </summary>
public static class ExamScoring
{
    public static ExamScoreResult Grade(ExamPaper paper, IReadOnlyDictionary<int, string> answers)
    {
        var details = new List<ScoredAnswer>();
        var objective = 0m;
        var pending = 0;

        foreach (var question in paper.Questions.OrderBy(q => q.Section).ThenBy(q => q.Number))
        {
            answers.TryGetValue(question.Id, out var raw);
            var submitted = (raw ?? "").Trim();

            switch (question.Section)
            {
                case QuestionSection.Essay:
                    pending++;
                    details.Add(new ScoredAnswer(question.Id, 0m, question.Score, true, "待人工评阅"));
                    break;

                case QuestionSection.MultipleChoice:
                {
                    var correct = NormalizeChoiceSet(question.Answer);
                    var given = NormalizeChoiceSet(submitted);
                    decimal awarded;
                    string? note;

                    if (given.Count == 0)
                    {
                        awarded = 0m;
                        note = "未作答";
                    }
                    else if (given.Any(k => !correct.Contains(k)))
                    {
                        awarded = 0m;
                        note = "错选，不得分";
                    }
                    else
                    {
                        awarded = Math.Round(question.Score * given.Count / correct.Count, 2, MidpointRounding.AwayFromZero);
                        note = given.Count == correct.Count ? null : "漏选，按比例给分";
                    }

                    objective += awarded;
                    details.Add(new ScoredAnswer(question.Id, awarded, question.Score, false, note));
                    break;
                }

                case QuestionSection.TrueFalse:
                {
                    var correct = NormalizeBool(question.Answer);
                    var given = NormalizeBool(submitted);
                    var awarded = correct is not null && given is not null && correct == given ? question.Score : 0m;
                    objective += awarded;
                    details.Add(new ScoredAnswer(question.Id, awarded, question.Score, false, awarded == 0 ? "答案不符" : null));
                    break;
                }

                default:
                {
                    var correct = NormalizeToken(question.Answer);
                    var given = NormalizeToken(submitted);
                    var awarded = correct.Length > 0 && correct == given ? question.Score : 0m;
                    objective += awarded;
                    details.Add(new ScoredAnswer(question.Id, awarded, question.Score, false, awarded == 0 ? "答案不符" : null));
                    break;
                }
            }
        }

        return new ExamScoreResult(objective, pending, details);
    }

    public static string NormalizeToken(string? value) =>
        (value ?? "").Trim().ToUpperInvariant().Replace(" ", "").Replace("，", ",");

    public static HashSet<char> NormalizeChoiceSet(string? value)
    {
        var token = NormalizeToken(value);
        return token.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToHashSet();
    }

    private static bool? NormalizeBool(string? value)
    {
        var token = NormalizeToken(value);
        return token switch
        {
            "√" or "对" or "正确" or "T" or "TRUE" or "1" => true,
            "×" or "X" or "错" or "错误" or "F" or "FALSE" or "0" => false,
            _ => null
        };
    }

    public static bool Passed(decimal total, int passScore) => total >= passScore;
}

/// <summary>报名与补考规则：补考间隔不少于七日；连续两次未通过者间隔三十日。</summary>
public static class ExamPolicy
{
    public const int RetakeGapDays = 7;
    public const int ConsecutiveFailGapDays = 30;

    public static DomainResult<int> RequiredGapDays(IReadOnlyList<ExamAttempt> previousAttempts,
        int retakeGapDays = RetakeGapDays, int consecutiveFailGapDays = ConsecutiveFailGapDays)
    {
        var graded = previousAttempts
            .Where(a => a.Status == AttemptStatus.Graded)
            .OrderByDescending(a => a.SubmittedAt ?? a.StartedAt)
            .ToList();

        if (graded.Count == 0) return DomainResult<int>.Success(0);
        if (graded[0].Passed) return DomainResult<int>.Fail("本科目已通过，无须补考；如需更高等级，应报考上级。");

        var consecutiveFails = 0;
        foreach (var attempt in graded)
        {
            if (attempt.Passed) break;
            consecutiveFails++;
        }

        return DomainResult<int>.Success(consecutiveFails >= 2 ? consecutiveFailGapDays : retakeGapDays);
    }

    public static DomainResult CheckRetakeWindow(IReadOnlyList<ExamAttempt> previousAttempts, DateTime now,
        int retakeGapDays = RetakeGapDays, int consecutiveFailGapDays = ConsecutiveFailGapDays)
    {
        var gap = RequiredGapDays(previousAttempts, retakeGapDays, consecutiveFailGapDays);
        if (!gap.Ok) return DomainResult.Fail(gap.Error!);

        var last = previousAttempts
            .Where(a => a.Status == AttemptStatus.Graded)
            .OrderByDescending(a => a.SubmittedAt ?? a.StartedAt)
            .FirstOrDefault();

        if (last is null || gap.Value == 0) return DomainResult.Success();

        var earliest = (last.SubmittedAt ?? last.StartedAt).AddDays(gap.Value);
        return now >= earliest
            ? DomainResult.Success()
            : DomainResult.Fail($"补考间隔不足：须于 {earliest:yyyy-MM-dd HH:mm} 之后方可再次报考（间隔 {gap.Value} 日）。");
    }

    /// <summary>准考证号：DF-年份-六位流水。</summary>
    public static string BuildTicketNumber(int year, int serial) =>
        $"DF-{year % 100:00}-{serial:000000}";

    /// <summary>证书编号：认证代码-级别-年份-流水。</summary>
    public static string BuildCertificateNumber(string certCode, int levelRank, int year, int serial) =>
        $"{certCode}-L{levelRank}-{year % 100:00}-{serial:0000}";
}


