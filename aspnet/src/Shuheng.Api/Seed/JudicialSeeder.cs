// ─────────────────────────────────────────────────────────────
// 文件：JudicialSeeder.cs
// 说明：司法模块的常驻基础数据。罪名目录按纲要第二十八章整理，管理员可增补；角色与目录均幂等写入，不覆盖已修改数据。
// 维护：新增罪名或调整幅度时，同步 PHP 版 JudicialSeeder 与手册罪名表。
// ─────────────────────────────────────────────────────────────

using Microsoft.EntityFrameworkCore;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Infrastructure;

namespace Shuheng.Api.Seed;

public static class JudicialSeeder
{
    public static async Task SeedAsync(ShuhengDbContext db, CancellationToken ct = default)
    {
        if (!await db.Roles.AnyAsync(r => r.Code == "JUDICIAL_INSPECTOR", ct))
        {
            db.Roles.Add(new Role
            {
                Code = "JUDICIAL_INSPECTOR", Name = "司法监察员", Rank = 60,
                IsAdministrative = false,
                Description = "独立监督司法工作之合法性与一致性，不得兼任中央工作委员会委员；行使抗诉与司法建议之权。"
            });
            await db.SaveChangesAsync(ct);
        }

        if (await db.OffenseDefinitions.AnyAsync(ct)) return;

        db.OffenseDefinitions.AddRange(
            O("J-474", "严重危害俱乐部存续罪", "第四百七十四条", SanctionType.Expulsion, SanctionType.Expulsion, 0, 0, 0, 0, true, true, false),
            O("J-475", "受贿罪", "第四百七十五条", SanctionType.Expulsion, SanctionType.Expulsion, 0, 0, 0, 0, true, true, false),
            O("J-476", "严重欺诈罪", "第四百七十六条", SanctionType.Suspension, SanctionType.Expulsion, 0, 150, 15, 30, true, true, false),
            O("J-477", "护航人员逃单罪", "第四百七十七条", SanctionType.Suspension, SanctionType.Expulsion, 0, 0, 7, 7, false, true, true),
            O("J-481", "失效任务罪", "第四百八十一条", SanctionType.Warning, SanctionType.Expulsion, 0, 0, 0, 0, false, true, false),
            O("J-482", "考核玩忽职守罪", "第四百八十二条", SanctionType.Fine, SanctionType.ExpulsionSuspended, 10, 20, 0, 5, false, true, false),
            O("J-483", "考核徇私舞弊罪", "第四百八十三条", SanctionType.Fine, SanctionType.Expulsion, 15, 25, 3, 7, false, true, false),
            O("J-485", "强迫干涉决策罪", "第四百八十五条", SanctionType.ExpulsionSuspended, SanctionType.Expulsion, 0, 0, 0, 0, true, true, false),
            O("J-486", "非法取得资格罪", "第四百八十六条", SanctionType.Expulsion, SanctionType.Expulsion, 0, 50, 0, 0, false, true, false),
            O("J-488", "威胁罪", "第四百八十八条", SanctionType.Suspension, SanctionType.Expulsion, 0, 0, 3, 7, false, true, false),
            O("J-489", "阻碍会员行使权利罪", "第四百八十九条", SanctionType.Suspension, SanctionType.Expulsion, 0, 0, 3, 30, false, true, false),
            O("J-490", "诽谤罪", "第四百九十条", SanctionType.Fine, SanctionType.Suspension, 30, 75, 3, 7, false, false, false),
            O("J-491", "诬告罪", "第四百九十一条", SanctionType.Suspension, SanctionType.Expulsion, 30, 50, 15, 30, false, true, false),
            O("J-492", "言语性骚扰罪", "第四百九十二条", SanctionType.Fine, SanctionType.Suspension, 30, 75, 3, 7, false, false, false),
            O("J-493", "机构玩忽职守罪", "第四百九十三条", SanctionType.Fine, SanctionType.Fine, 50, 100, 0, 0, false, false, false),
            O("J-494", "违规执行司法与执法工作罪", "第四百九十四条", SanctionType.Expulsion, SanctionType.Expulsion, 0, 0, 0, 0, false, true, false),
            O("J-495", "冒用名义罪", "第四百九十五条", SanctionType.Suspension, SanctionType.Expulsion, 20, 40, 5, 15, false, true, false),
            O("J-497", "擅用标识罪", "第四百九十七条", SanctionType.Fine, SanctionType.RightsDeprivation, 10, 15, 0, 7, false, false, false),
            O("J-498", "非法查阅会员信息罪", "第四百九十八条", SanctionType.ExpulsionSuspended, SanctionType.Expulsion, 30, 0, 3, 3, true, true, false),
            O("J-500", "妨碍公务罪", "第五百条", SanctionType.Suspension, SanctionType.Expulsion, 0, 0, 3, 30, false, true, false),
            O("J-503", "违规发布广告罪", "第五百零三条", SanctionType.Warning, SanctionType.Suspension, 10, 20, 3, 7, false, false, false),
            O("J-504", "虚假广告罪", "第五百零四条", SanctionType.Suspension, SanctionType.ExpulsionSuspended, 20, 50, 5, 15, false, true, false),
            O("J-506", "越权承诺广告罪", "第五百零六条", SanctionType.Suspension, SanctionType.Suspension, 20, 40, 3, 7, false, false, false),
            O("J-507", "违规引流罪", "第五百零七条", SanctionType.Warning, SanctionType.ExpulsionSuspended, 10, 10, 3, 5, false, true, false),
            O("J-510", "严重违规广告罪", "第五百一十条", SanctionType.Expulsion, SanctionType.Expulsion, 0, 0, 0, 0, true, true, true),
            O("J-511", "非法剥夺权利罪", "第五百一十一条", SanctionType.Suspension, SanctionType.ExpulsionSuspended, 0, 0, 3, 30, false, true, false),
            O("J-512", "盗用身份罪", "第五百一十二条", SanctionType.Suspension, SanctionType.Expulsion, 30, 50, 15, 30, false, true, false),
            O("J-513", "散布隐私罪", "第五百一十三条", SanctionType.Fine, SanctionType.Suspension, 30, 75, 3, 7, false, false, false),
            O("J-515", "虚假评价罪", "第五百一十五条", SanctionType.Warning, SanctionType.Suspension, 10, 20, 3, 7, false, false, false),
            O("J-516", "胁迫评价罪", "第五百一十六条", SanctionType.Suspension, SanctionType.Suspension, 20, 40, 3, 15, false, false, false),
            O("J-517", "伪造评价罪", "第五百一十七条", SanctionType.ExpulsionSuspended, SanctionType.Expulsion, 15, 25, 3, 7, false, true, false),
            O("J-518", "恶意刷单罪", "第五百一十八条", SanctionType.Suspension, SanctionType.ExpulsionSuspended, 30, 50, 5, 15, false, true, false),
            O("J-521", "报复检举人罪", "第五百二十一条", SanctionType.Suspension, SanctionType.ExpulsionSuspended, 30, 50, 5, 15, false, true, false),
            O("J-522", "泄露检举人罪", "第五百二十二条", SanctionType.Suspension, SanctionType.Expulsion, 50, 100, 15, 30, true, true, false),
            O("J-523", "诬告陷害检举罪", "第五百二十三条", SanctionType.Suspension, SanctionType.Expulsion, 30, 50, 15, 30, false, true, false),
            O("J-525", "骚扰检举人罪", "第五百二十五条", SanctionType.Suspension, SanctionType.Expulsion, 0, 0, 3, 30, false, true, true),
            O("J-527", "挪用资金罪", "第五百二十七条", SanctionType.Fine, SanctionType.Suspension, 0, 0, 3, 7, true, false, false),
            O("J-528", "擅动资金罪", "第五百二十八条", SanctionType.Fine, SanctionType.Fine, 0, 0, 0, 0, true, false, false),
            O("J-529", "泄露机密罪", "第五百二十九条", SanctionType.Suspension, SanctionType.Expulsion, 50, 100, 5, 15, true, true, true),
            O("J-530", "买卖秘密罪", "第五百三十条", SanctionType.Suspension, SanctionType.Expulsion, 50, 100, 15, 30, true, true, true),
            O("J-538", "扰乱会议秩序罪", "第五百三十八条", SanctionType.Warning, SanctionType.ExpulsionSuspended, 20, 50, 3, 7, false, true, false),
            O("J-539", "扰乱工作秩序罪", "第五百三十九条", SanctionType.Suspension, SanctionType.Expulsion, 0, 0, 3, 30, false, true, false),
            O("J-540", "扰乱平台秩序罪", "第五百四十条", SanctionType.Warning, SanctionType.RightsDeprivation, 10, 20, 3, 7, false, false, false),
            O("J-541", "聚众扰乱俱乐部秩序罪", "第五百四十一条", SanctionType.Suspension, SanctionType.ExpulsionSuspended, 50, 100, 5, 30, false, true, false),
            O("J-542", "寻衅滋事扰乱秩序罪", "第五百四十二条", SanctionType.Suspension, SanctionType.ExpulsionSuspended, 20, 50, 3, 7, false, true, false)
        );
        await db.SaveChangesAsync(ct);
    }

    private static OffenseDefinition O(string code, string name, string article, SanctionType min,
        SanctionType max, decimal fineMin, decimal fineMax, int suspensionMin, int suspensionMax,
        bool confiscation, bool expulsion, bool unwelcome) => new()
    {
        Code = code, Name = name, Article = article, MinSanction = min, MaxSanction = max,
        FineMin = fineMin, FineMax = fineMax, SuspensionMinDays = suspensionMin,
        SuspensionMaxDays = suspensionMax, AllowsConfiscation = confiscation,
        AllowsExpulsion = expulsion, AllowsUnwelcomeList = unwelcome,
        Notes = "依纲要第二十八章整理；具体裁量应结合第二十七章从重、从轻、减轻规则。"
    };
}
