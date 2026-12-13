// ─────────────────────────────────────────────────────────────
// 文件：ExamSeedData.cs
// 说明：科技工作团样卷题库。集中存放题干、选项、标准答案与解析，供种子试卷使用；题目内容与评分规则由 ExamRules 统一解释。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Text.Json;
using Shuheng.Domain;

namespace Shuheng.Api.Seed;

/// <summary>
/// 科工团样卷题目。题干、选项与标准答案取自《Dfrisc俱乐部科技工作团考试试卷》，
/// 评分口径依纲要第一百七十六条：客观题据标准答案判分，多选错选不得分、漏选按比例。
/// </summary>
public static class ExamSeedData
{
    public sealed record SeedQuestion(
        QuestionSection Section, int Number, string Stem, string OptionsJson,
        string Answer, decimal Score, string ClozeGroup = "", string Explanation = "");

    private static string Options(params (string Key, string Text)[] options) =>
        JsonSerializer.Serialize(options.Select(o => new { key = o.Key, text = o.Text }));

    public static List<SeedQuestion> TechCorpsPaper()
    {
        var list = new List<SeedQuestion>();

        // 一、单项选择（20 题 × 2 分 = 40 分）
        var singles = new (string Stem, string[] Options, string Answer)[]
        {
            ("C# 中执行 int x = 7 / 2; 之后，x 之值为？", ["3.5", "4", "3", "编译错误"], "C"),
            ("技术标准草案公示征求意见，期间不得少于？", ["三日", "五日", "七日", "十五日"], "C"),
            ("成员向科技工作团提交 AI 辅助完成之脚本，脚本之缺陷引致之责任归谁？", ["AI 工具", "科技工作团", "提交者本人", "中央工作局"], "C"),
            ("下列 C# 类型中，属引用类型者是？", ["string", "int", "bool", "double"], "A"),
            ("平台提现功能全面中断，应于多久内作出首次公告？", ["二小时", "十二小时", "二十四小时", "四十八小时"], "A"),
            ("考试成绩由谁评审、决定并核算？", ["中央工作局", "中央工作委员会", "中央秘书处", "各机关自行"], "B"),
            ("for (int i = 1; i <= 3; i++) 之循环体共执行几次？", ["2 次", "3 次", "4 次", "0 次"], "B"),
            ("代码经评审合并后，验收测试应对照什么进行？", ["团长之口头意见", "需求文档之验收标准", "同类软件之功能", "会员投票结果"], "B"),
            ("机关任职人员卸任，其生产环境访问权限应如何处理？", ["保留一月以观后效", "卸任之日变更或收回", "由本人自行保管", "移交全体成员"], "B"),
            ("试题之保密期，至何时为止？", ["开考前", "阅卷结束前", "公布成绩前", "永不解密"], "A"),
            ("生成的代码调用了一个本机并不存在的方法，正确的做法是？", ["反复重试同一段代码", "查证官方文档，改用真实存在的 API 并自行测试", "原样提交", "注释掉后提交"], "B"),
            ("标准实施满一年，且相关平台规则发生重大变化，应？", ["继续沿用", "径行废止", "复审，须修订者依程序以新版本号发布", "改由其他机关重立"], "C"),
            ("同名之内部出版物，其不同版本能否并行流通？", ["能", "不能", "经责任编辑同意能", "仅电子版能"], "B"),
            ("本地程序处理会员提供之文件路径，应首先？", ["直接读取", "校验路径之合法性", "重命名后再读", "转交他人处理"], "B"),
            ("构成正式标准之技术规范，其制定程序是？", ["由团长径行决定", "立项→公示征求意见→合议→经中央工作委员会审议→中央工作局审定公布", "由会长钦定", "平台公告即生效"], "B"),
            ("C# 中执行 double y = 7.0 / 2; 之后，y 之值为？", ["3", "3.5", "4", "编译错误"], "B"),
            ("平台重要数据之备份，应至少保存一份？", ["纸质备份", "异地备份", "口头备份", "加密后删除原文"], "B"),
            ("因平台故障而顺延之任务时限，是否计入会员逾期？", ["计入", "不得计入", "由委托人决定", "由接单人决定"], "B"),
            ("承接人拒绝加急请求者，应否受不利评价？", ["应", "不应", "由派单管理员酌定", "由委托人决定"], "B"),
            ("平台之代码与脚本，应纳入什么管理？", ["口头管理", "版本管理", "纸质登记", "无须管理"], "B")
        };

        var number = 1;
        foreach (var (stem, options, answer) in singles)
        {
            list.Add(new SeedQuestion(QuestionSection.SingleChoice, number++, stem,
                Options(("A", options[0]), ("B", options[1]), ("C", options[2]), ("D", options[3])),
                answer, 2m));
        }

        // 二、多项选择（5 题 × 6 分 = 30 分）
        var multiples = new (string Stem, string[] Options, string Answer)[]
        {
            ("下列事项，须经中央工作委员会审议或决定者有？",
                ["作品之发布", "标准草案之审定", "日常费用之报销", "审校异议之最终决定"], "ABD"),
            ("下列 C# 语句，正确者有？", ["int x = 5;", "string s = 'abc';", "double d = 3.14;", "int y = \"5\";"], "AC"),
            ("关于 AI 辅助编程，正确之做法有？",
                ["逐行理解生成之代码", "实际测试后再提交", "原样照搬以提升效率", "对 AI 给出之 API 查证文档核实"], "ABD"),
            ("平台提现全面中断，正确之应对包括？",
                ["二小时内公告并持续更新", "即组织抢修", "隐瞒至修复后轻描淡写", "受影响期间不得计为会员逾期"], "ABD"),
            ("关于技术标准与代码之管理，正确者有？",
                ["代码与脚本纳入版本管理并依规定存档", "构成正式标准者依标准制定程序办理",
                 "未经备案与上报者不得作为验收依据", "标准由团长口头发布即生效"], "ABC")
        };

        number = 1;
        foreach (var (stem, options, answer) in multiples)
        {
            list.Add(new SeedQuestion(QuestionSection.MultipleChoice, number++, stem,
                Options(("A", options[0]), ("B", options[1]), ("C", options[2]), ("D", options[3])),
                answer, 6m, "", "错选不得分；漏选按正确选项比例给分。"));
        }

        // 三、判断（5 题 × 2 分 = 10 分）
        var judgements = new (string Stem, string Answer)[]
        {
            ("标准草案经科技工作团合议通过后，报中央工作委员会审议。", "√"),
            ("C# 中 string 属于值类型。", "×"),
            ("AI 已保证代码正确，故无须测试即可提交。", "×"),
            ("承接人拒绝加急请求者，应受不利评价。", "×"),
            ("卸任人员之交接清单，应由交接双方签署并公布。", "√")
        };

        number = 1;
        foreach (var (stem, answer) in judgements)
        {
            list.Add(new SeedQuestion(QuestionSection.TrueFalse, number++, stem, "[]", answer, 2m,
                "", "答“√”或“×”，亦可作“对／错”。"));
        }

        // 四、完形填空（5 空 × 2 分 = 10 分）
        var cloze = new (string Stem, string[] Options, string Answer)[]
        {
            ("科技工作团制定标准，应先〔1〕____，载明制定目的、适用范围、进度与负责人。", ["立项", "发布", "归档", "免审"], "A"),
            ("草案完成后，应于数字平台公示不少于〔2〕____，征求相关会员与机关之意见。", ["三日", "五日", "七日", "十五日"], "C"),
            ("合议通过后，报〔3〕____审议。", ["中央秘书处", "中央工作委员会", "全体会员大会", "文艺工作团"], "B"),
            ("经批准者，报〔4〕____公布施行。", ["科技工作团", "审计员", "中央工作局", "团长"], "C"),
            ("标准实施满〔5〕____，应予复审。", ["一个月", "半年", "一年", "三年"], "C")
        };

        number = 1;
        foreach (var (stem, options, answer) in cloze)
        {
            list.Add(new SeedQuestion(QuestionSection.Cloze, number++, stem,
                Options(("A", options[0]), ("B", options[1]), ("C", options[2]), ("D", options[3])),
                answer, 2m, "标准制定程序"));
        }

        // 五、简答（10 + 15 + 25 = 50 分）
        list.Add(new SeedQuestion(QuestionSection.Essay, 1,
            "简述考试之命题与审议程序，及试题保密之要求。", "[]",
            "命题：中央工作委员会命题；试题经中央工作局审议通过方可使用，未通过者退回重命；" +
            "保密：试题于开考前属考核机密；泄露、窃取或探询者依处罚章处理，并取消相关考生成绩。",
            10m, "", "每点 2.5 分。"));

        list.Add(new SeedQuestion(QuestionSection.Essay, 2,
            "阅读代码，指出至少三处问题（语法、逻辑、健壮性各有所指），并说明改法：" +
            "static double FinalPrice(double[] prices, double discount) { double total = 0; " +
            "foreach (double p in prices) total = total + p * discount; return total; }",
            "[]",
            "①语法：double total = 0 缺分号；②逻辑：p * discount 为减免额，应累加折后价 total += p * (1 - discount)；" +
            "③健壮性：未校验 discount 范围（0 ≤ discount < 1），未处理 prices 为空或空引用。",
            15m, "", "语法 3 分、逻辑 6 分、健壮性 6 分。"));

        list.Add(new SeedQuestion(QuestionSection.Essay, 3,
            "写出任务编号生成器核心方法 GenerateId(string date, string seq) 之 C# 代码（date 形如 20261031，" +
            "seq 为 1—999），并说明该工具发布前须履行之程序。",
            "[]",
            "代码：DateTime.TryParseExact 校验八位日期；int.TryParse 且 1—999；seq.ToString(\"000\") 补零；" +
            "返回 $\"RW-{date}-{seq3}\"；非法返回 null。程序：立项与需求文档、代码评审与测试、" +
            "备案与上报、发布窗口公告、随附使用说明与已知问题、版本存档。",
            25m, "", "代码 12 分，程序 13 分。"));

        return list;
    }
}


