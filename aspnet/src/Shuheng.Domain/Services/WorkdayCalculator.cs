// ─────────────────────────────────────────────────────────────
// 文件：WorkdayCalculator.cs
// 说明：工作日计算。跳过周六周日，按自然日推进直到累计所需工作日，用于书籍号等对外承诺时限。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

namespace Shuheng.Domain.Services;

/// <summary>
/// 工作日计算。平台不内置法定节假日表，按周一至周五计算；
/// 若以后接入节假日表，只改此一处即可。
/// </summary>
public static class WorkdayCalculator
{
    public static DateTime AddWorkdays(DateTime start, int workdays)
    {
        if (workdays <= 0)
            return start;

        var cursor = start;
        var added = 0;
        while (added < workdays)
        {
            cursor = cursor.AddDays(1);
            if (cursor.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                added++;
        }

        return cursor;
    }
}


