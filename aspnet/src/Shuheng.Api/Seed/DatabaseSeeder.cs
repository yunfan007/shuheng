// ─────────────────────────────────────────────────────────────
// 文件：DatabaseSeeder.cs
// 说明：开发/首次启动种子数据。建立机关树、角色、会员、职务、制度、认证、试卷、事项类型和演示业务；种子只在数据库为空时执行，避免覆盖真实数据。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shuheng.Domain;
using Shuheng.Domain.Entities;
using Shuheng.Domain.Services;
using Shuheng.Infrastructure;
using Shuheng.Infrastructure.Security;
using TaskStatus = Shuheng.Domain.TaskStatus;

namespace Shuheng.Api.Seed;

/// <summary>
/// 首次启动的数据初始化：机关、职务、会员、制度文本、代码表、认证与样卷。
/// 制度文本自 Seed/*.json 导入（由 docs 目录下的原始 docx 解析而来，逐条对应，不作删节）。
/// </summary>
public sealed class DatabaseSeeder(
    ShuhengDbContext db,
    PasswordHasher hasher,
    IConfiguration config,
    IHostEnvironment environment,
    ILogger<DatabaseSeeder> logger)
{
    public const string DefaultPassword = "Dfrisc@2026!";

    // 演示会员共享初始化口令，故配置开关只能在开发环境生效，不能在正式库创建演示特权账号。
    private bool SeedDemo => environment.IsDevelopment() && config.GetValue("Platform:SeedDemoData", true);

    public async Task SeedAsync(CancellationToken ct = default)
    {
        if (await db.Members.AnyAsync(ct))
        {
            logger.LogInformation("数据库已初始化，跳过种子数据。");
            return;
        }

        logger.LogInformation("开始初始化枢衡基础数据…");
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var units = await SeedOrgUnitsAsync(ct);
        var roles = await SeedRolesAsync(ct);
        var members = await SeedMembersAsync(units, roles, ct);
        await SeedMatterTypesAsync(ct);
        await SeedCodeTablesAsync(ct);
        await SeedCertificationAsync(ct);
        if (SeedDemo)
        {
            await SeedExamAsync(ct);
            await SeedDemoBusinessAsync(units, members, ct);
        }
        await SeedSettingsAsync(ct);

        await tx.CommitAsync(ct);
        logger.LogInformation("初始化完成：{Units} 个机关、{Members} 名会员、{Types} 类通用事项。",
            units.Count, members.Count, await db.MatterTypes.CountAsync(ct));
    }

    private async Task<Dictionary<string, OrgUnit>> SeedOrgUnitsAsync(CancellationToken ct)
    {
        var assembly = new OrgUnit
        {
            Name = "全体会员大会", ShortName = "大会", Code = "ASSEMBLY",
            Type = OrgUnitType.Assembly,
            Description = "由全体会员组成之最高议事机关，非常设；以线上全员投票行使选举、驳回、创制与协赞四权。",
            Level = 1, SortOrder = 0
        };
        var standing = new OrgUnit
        {
            Name = "全体会员大会常务机构", ShortName = "常委会", Code = "ASSEMBLY_STANDING",
            Type = OrgUnitType.StandingCommittee,
            Description = "由全体会员大会选举产生之常务机构，非常设行政层级；成员不超过五人，每届任期三个月，最多连任四届。",
            SeatLimit = 5, SeatPolicy = SeatPolicy.Max, SelectionMode = SelectionMode.Elected,
            TermMonths = 3, MaxConsecutiveTerms = 4, SeatRoleCodes = "STANDING_COMMITTEE_MEMBER",
            Level = 1, SortOrder = 1
        };
        var bureau = new OrgUnit
        {
            Name = "中央工作局", ShortName = "工作局", Code = "BUREAU",
            Type = OrgUnitType.Bureau,
            Description = "统管行政、立法、定税与赦免，为俱乐部最高行政机关。由会长、副会长二人组成，席位固定，不得增补或裁撤。",
            SeatLimit = 2, SeatPolicy = SeatPolicy.Fixed, SelectionMode = SelectionMode.Succession,
            SeatRoleCodes = "FOUNDER,VICE_FOUNDER",
            Level = 1, SortOrder = 2
        };
        var committee = new OrgUnit
        {
            Name = "中央工作委员会", ShortName = "工委会", Code = "COMMITTEE",
            Type = OrgUnitType.Committee, Level = 1, SortOrder = 3,
            Description = "掌管司法、公诉、抗诉与执法，并办理会籍、考试与认证。"
        };
        var secretariat = new OrgUnit
        {
            Name = "中央秘书处", ShortName = "秘书处", Code = "SECRETARIAT",
            Type = OrgUnitType.Secretariat, Level = 1, SortOrder = 4,
            Description = "收集民意、编定书籍号、管理文书档案与平台权限。"
        };
        var audit = new OrgUnit
        {
            Name = "审计席", ShortName = "审计", Code = "AUDIT_BOARD",
            Type = OrgUnitType.AuditBoard,
            Description = "由全体会员大会选举产生之独立审计机构；审计员二人，每届任期一年，最多连任二届。",
            SeatLimit = 2, SeatPolicy = SeatPolicy.Fixed, SelectionMode = SelectionMode.Elected,
            TermMonths = 12, MaxConsecutiveTerms = 2, SeatRoleCodes = "AUDITOR",
            Level = 1, SortOrder = 5
        };
        var bureauOffice = new OrgUnit
        {
            Name = "中央工作局办公室", ShortName = "工作局办公室", Code = "BUREAU_OFFICE",
            Type = OrgUnitType.Department, Parent = bureau, Level = 2, SortOrder = 6,
            Description = "承办工作局日常事务、会务与文书；办公室人员不占工作局合议席位。"
        };
        var artsCorps = new OrgUnit
        {
            Name = "文艺工作团", ShortName = "文工团", Code = "ARTS_CORPS",
            Type = OrgUnitType.Corps, Parent = bureau, Level = 2, SortOrder = 7,
            Description = "文艺创作、出版与相关任务。"
        };
        var techCorps = new OrgUnit
        {
            Name = "科技工作团", ShortName = "科工团", Code = "TECH_CORPS",
            Type = OrgUnitType.Corps, Parent = bureau, Level = 2, SortOrder = 8,
            Description = "技术标准、工具链、科技项目与考试命题。"
        };
        var agency = new OrgUnit
        {
            Name = "文艺工作团中国通史编辑工作特别公署", ShortName = "通史编辑公署", Code = "HISTORY_AGENCY",
            Type = OrgUnitType.Agency, Parent = artsCorps, Level = 3, SortOrder = 9,
            Description = "依纲要第十七章设立之常设半分离机构，办理《中国通史》编辑事务。"
        };
        var typesetting = new OrgUnit
        {
            Name = "排版事务处", ShortName = "排版处", Code = "TYPESETTING",
            Type = OrgUnitType.Department, Parent = techCorps, Level = 3, SortOrder = 10,
            Description = "承办排版人员认证之考务与源文件校订。"
        };
        var operations = new OrgUnit
        {
            Name = "平台运营部", ShortName = "运营部", Code = "OPERATIONS",
            Type = OrgUnitType.Department, Parent = secretariat, Level = 2, SortOrder = 11,
            Description = "数字平台之承建、运营与安全。"
        };

        db.OrgUnits.AddRange(assembly, standing, bureau, committee, secretariat, audit, bureauOffice,
            artsCorps, techCorps, agency, typesetting, operations);
        await db.SaveChangesAsync(ct);

        return db.OrgUnits.ToDictionary(u => u.Code, u => u);
    }

    private async Task<Dictionary<string, Role>> SeedRolesAsync(CancellationToken ct)
    {
        var roles = new[]
        {
            new Role { Code = "FOUNDER", Name = "会长", Rank = 100, IsAdministrative = true, Description = "终身在位，总揽全局，指定继承人。" },
            new Role { Code = "VICE_FOUNDER", Name = "副会长", Rank = 95, IsAdministrative = true, Description = "会同会长审议重大事项。" },
            new Role { Code = "BUREAU_STAFF", Name = "工作局秘书", Rank = 65, IsAdministrative = true, Description = "办理工作局日常会务、文书与协调；不占工作局合议席位。" },
            new Role { Code = "STANDING_COMMITTEE_MEMBER", Name = "常务委员", Rank = 90, IsAdministrative = false, Description = "全体会员大会常务机构成员，由大会选举产生，每届三个月；行使监督权，不承担日常行政管理。" },
            new Role { Code = "COMMITTEE_MEMBER", Name = "中央工作委员会委员", Rank = 80, IsAdministrative = true, Description = "行使司法、公诉、抗诉与执法之职。" },
            new Role { Code = "SECRETARY", Name = "中央秘书处秘书", Rank = 70, IsAdministrative = true, Description = "文书、档案、书籍号与平台权限之经办。" },
            new Role { Code = "CORPS_LEADER", Name = "工作团团长", Rank = 75, IsAdministrative = true, Description = "本团业务、项目与人员之统筹。" },
            new Role { Code = "AGENCY_DIRECTOR", Name = "公署主任", Rank = 70, IsAdministrative = true, Description = "公署自治范围内事项之决定与签署。" },
            new Role { Code = "AUDITOR", Name = "审计员", Rank = 50, IsAdministrative = false, Description = "独立查账，中枢须限期答复。" },
            new Role { Code = "MEMBER", Name = "会员", Rank = 10, IsAdministrative = false, Description = "享有纲要所定之基本权利。" }
        };

        db.Roles.AddRange(roles);
        await db.SaveChangesAsync(ct);
        return roles.ToDictionary(r => r.Code, r => r);
    }

    private async Task<Dictionary<string, Member>> SeedMembersAsync(
        IReadOnlyDictionary<string, OrgUnit> units, IReadOnlyDictionary<string, Role> roles, CancellationToken ct)
    {
        var founderPassword = config["Platform:FounderPassword"];
        if (!SeedDemo && (string.IsNullOrWhiteSpace(founderPassword) || founderPassword.Length < 12 ||
                          founderPassword.Trim() == DefaultPassword))
            throw new InvalidOperationException("初始化正式库须设置 Platform__FounderPassword（至少 12 位且不得使用演示口令）。");
        if (string.IsNullOrWhiteSpace(founderPassword)) founderPassword = DefaultPassword;
        var passwordHash = hasher.Hash(founderPassword);

        Member Make(string handle, string name, string email, string? orgCode,
            MemberCategory category, bool founder = false) => new()
        {
            Handle = handle,
            Nickname = handle,
            DisplayName = name,
            Email = email,
            PasswordHash = passwordHash,
            OrgUnitId = orgCode is null ? null : units[orgCode].Id,
            Category = category,
            Status = MemberStatus.Active,
            IsFounder = founder,
            ForcePasswordChange = founder && !SeedDemo,
            JoinedAt = SeedDemo ? DateTime.UtcNow.AddYears(-1) : DateTime.UtcNow,
            Contact = email
        };

        var founder = Make("founder", "会长", "founder@example.org", "BUREAU", MemberCategory.Institutional, true);
        if (!SeedDemo)
        {
            db.Members.Add(founder);
            await db.SaveChangesAsync(ct);
            Appoint(founder, "FOUNDER", "BUREAU", true);
            await db.SaveChangesAsync(ct);
            return new Dictionary<string, Member> { ["founder"] = founder };
        }

        var vice = Make("vice", "副会长", "vice@example.org", "BUREAU", MemberCategory.Institutional);
        var bureau = Make("bureau", "局务秘书", "bureau@example.org", "BUREAU_OFFICE", MemberCategory.Institutional);
        var judge = Make("judge", "工委会委员", "judge@example.org", "COMMITTEE", MemberCategory.Institutional);
        var secretary = Make("secretary", "秘书处秘书", "secretary@example.org", "SECRETARIAT", MemberCategory.Institutional);
        var arts = Make("arts", "文工团团长", "arts@example.org", "ARTS_CORPS", MemberCategory.Institutional);
        var tech = Make("tech", "科工团团长", "tech@example.org", "TECH_CORPS", MemberCategory.Institutional);
        var auditor = Make("auditor", "审计员", "auditor@example.org", "AUDIT_BOARD", MemberCategory.Institutional);
        // 普通会员不加入任何机关；护航人员持护航类证件，也不因接单而成为机构成员。
        var member = Make("member", "会员甲", "member@example.org", null, MemberCategory.Client);
        var escort = Make("escort", "护航甲", "escort@example.org", null, MemberCategory.Escort);

        db.Members.AddRange(founder, vice, bureau, judge, secretary, arts, tech, auditor, member, escort);
        await db.SaveChangesAsync(ct);

        void Appoint(Member m, string roleCode, string? orgCode, bool top = false) =>
            db.Appointments.Add(new Appointment
            {
                MemberId = m.Id,
                RoleId = roles[roleCode].Id,
                OrgUnitId = orgCode is null ? null : units[orgCode].Id,
                StartAt = SeedDemo ? DateTime.UtcNow.AddYears(-1) : DateTime.UtcNow,
                Note = top ? "首任" : ""
            });

        Appoint(founder, "FOUNDER", "BUREAU", true);
        Appoint(vice, "VICE_FOUNDER", "BUREAU");
        Appoint(bureau, "BUREAU_STAFF", "BUREAU_OFFICE");
        Appoint(judge, "COMMITTEE_MEMBER", "COMMITTEE");
        Appoint(secretary, "SECRETARY", "SECRETARIAT");
        Appoint(arts, "CORPS_LEADER", "ARTS_CORPS");
        Appoint(tech, "CORPS_LEADER", "TECH_CORPS");
        Appoint(auditor, "AUDITOR", "AUDIT_BOARD");
        Appoint(member, "MEMBER", null);
        Appoint(escort, "MEMBER", null);

        await db.SaveChangesAsync(ct);

        return new Dictionary<string, Member>
        {
            ["founder"] = founder, ["vice"] = vice, ["bureau"] = bureau, ["judge"] = judge,
            ["secretary"] = secretary, ["arts"] = arts, ["tech"] = tech,
            ["auditor"] = auditor, ["member"] = member, ["escort"] = escort
        };
    }

    /// <summary>
    /// 通用事项类型种子。平台不预置法规全文，而是把「条款要求能办的事」做成可配置事项：
    /// 表单、审批方式、时限、编号、收费、出证都在数据里，管理员可继续增删。
    /// </summary>
    private async Task SeedMatterTypesAsync(CancellationToken ct)
    {
        async Task Add(string code, string name, string category, string description, string schema,
            string prefix, int slaDays, MatterApprovalMode mode, decimal fee, string? feeNote,
            string? certificatePrefix, bool requiresAttachment, int sortOrder)
        {
            db.MatterTypes.Add(new MatterType
            {
                Code = code, Name = name, Category = category, Description = description,
                FormSchema = schema, NumberPrefix = prefix, SlaDays = slaDays, ApprovalMode = mode,
                FeeAmount = fee, FeeNote = feeNote, CertificatePrefix = certificatePrefix,
                RequiresAttachment = requiresAttachment, SortOrder = sortOrder
            });
            await Task.CompletedTask;
        }

        await Add("MB-CARD", "会员证件申领", "会员与证件",
            "依会员与证件章，申领或换发会员证；逐级核验后出证。",
            """
            [
              {"key":"kind","label":"证件类型","type":"select","required":true,"title":true,"options":["会员证","工作证","特别通行证"]},
              {"key":"reason","label":"申领事由","type":"textarea","required":true},
              {"key":"photoNote","label":"照片说明","type":"text","required":false,"placeholder":"如已上传近照，请注明文件名"}
            ]
            """, "MB", 7, MatterApprovalMode.TargetChain, 0m, null, "MEM", false, 1);

        await Add("MB-PROOF", "会员关系证明", "会员与证件",
            "开具在册、职务、会龄等证明，供对外使用。",
            """
            [
              {"key":"purpose","label":"证明用途","type":"text","required":true,"title":true},
              {"key":"items","label":"需证明事项","type":"textarea","required":true}
            ]
            """, "MBP", 3, MatterApprovalMode.TargetChain, 0m, null, "PROOF", false, 2);

        await Add("MB-CHANGE", "会籍变更备案", "会员与证件",
            "机关调动、称谓变更、联系方式变更等备案。",
            """
            [
              {"key":"changeType","label":"变更类型","type":"select","required":true,"title":true,"options":["机关调动","称谓变更","联系方式变更","其它"]},
              {"key":"detail","label":"变更内容","type":"textarea","required":true}
            ]
            """, "MBC", 5, MatterApprovalMode.Auto, 0m, null, null, false, 3);

        await Add("FIN-RECEIPT", "收费票据开具", "财务与收费",
            "会费、工本费、违约金等收款后开具票据，票号自动生成。",
            """
            [
              {"key":"payer","label":"缴款人","type":"text","required":true,"title":true},
              {"key":"item","label":"收费项目","type":"text","required":true},
              {"key":"amount","label":"金额（元）","type":"money","required":true},
              {"key":"period","label":"所属期间","type":"text","required":false}
            ]
            """, "FIN", 3, MatterApprovalMode.Auto, 0m, null, "RCPT", false, 4);

        await Add("FIN-REFUND", "退费申请", "财务与收费",
            "多缴、错缴或事项取消后的退费。",
            """
            [
              {"key":"receiptNo","label":"原票据号","type":"text","required":true,"title":true},
              {"key":"amount","label":"退费金额（元）","type":"money","required":true},
              {"key":"reason","label":"退费理由","type":"textarea","required":true}
            ]
            """, "REF", 10, MatterApprovalMode.TargetChain, 0m, null, null, false, 5);

        await Add("FIN-BUDGET", "预算调整备案", "财务与收费",
            "机关预算科目间调剂或追加，报工作局备案。",
            """
            [
              {"key":"orgUnit","label":"机关","type":"text","required":true},
              {"key":"fromItem","label":"调出科目","type":"text","required":true},
              {"key":"toItem","label":"调入科目","type":"text","required":true,"title":true},
              {"key":"amount","label":"金额（元）","type":"money","required":true},
              {"key":"reason","label":"理由","type":"textarea","required":true}
            ]
            """, "BUD", 7, MatterApprovalMode.TargetChain, 0m, null, null, false, 6);

        await Add("DOC-SEAL", "用印申请", "文书与档案",
            "文书、证明、协议等用印；批准后由秘书处加盖并留痕。",
            """
            [
              {"key":"docName","label":"文书名称","type":"text","required":true,"title":true},
              {"key":"copies","label":"份数","type":"number","required":true},
              {"key":"seal","label":"印章","type":"select","required":true,"options":["会印","工作局印","秘书处印","公署印"]},
              {"key":"purpose","label":"用途","type":"textarea","required":true}
            ]
            """, "SEAL", 2, MatterApprovalMode.TargetChain, 0m, null, null, true, 7);

        await Add("DOC-ARCHIVE", "档案借阅", "文书与档案",
            "借阅归档文书，须注明档号、用途与归还日期。",
            """
            [
              {"key":"archiveNo","label":"档号","type":"text","required":true,"title":true},
              {"key":"purpose","label":"借阅用途","type":"textarea","required":true},
              {"key":"returnDate","label":"拟归还日期","type":"date","required":true}
            ]
            """, "ARC", 3, MatterApprovalMode.TargetChain, 0m, null, null, false, 8);

        await Add("DOC-DELIVER", "文书送达", "文书与档案",
            "向会员或外部单位送达文书，登记送达方式与凭证。",
            """
            [
              {"key":"receiver","label":"受送达人","type":"text","required":true,"title":true},
              {"key":"docName","label":"文书名称","type":"text","required":true},
              {"key":"method","label":"送达方式","type":"select","required":true,"options":["站内送达","电子邮件","邮寄","当面签收"]},
              {"key":"address","label":"地址/邮箱","type":"text","required":false}
            ]
            """, "DLV", 2, MatterApprovalMode.Auto, 0m, null, null, false, 9);

        await Add("DOC-COPY", "文书副本申领", "文书与档案",
            "申领已公布文书的副本或摘录，按份收取工本费。",
            """
            [
              {"key":"docName","label":"文书名称","type":"text","required":true,"title":true},
              {"key":"copies","label":"份数","type":"number","required":true},
              {"key":"purpose","label":"用途","type":"text","required":false}
            ]
            """, "COPY", 3, MatterApprovalMode.Auto, 5m, "每份 5 元工本费，办结前缴纳。", null, false, 10);

        await Add("PUB-PRINT", "出版印行备案", "对外与出版",
            "书籍、期刊印行前备案，登记书籍号、印数与承印方。",
            """
            [
              {"key":"bookName","label":"书名","type":"text","required":true,"title":true},
              {"key":"bookNumber","label":"书籍号","type":"text","required":true,"placeholder":"如 927-26001"},
              {"key":"copies","label":"印数","type":"number","required":true},
              {"key":"printer","label":"承印方","type":"text","required":true}
            ]
            """, "PUB", 10, MatterApprovalMode.TargetChain, 0m, null, null, true, 11);

        await Add("PUB-AD", "广告刊布申请", "对外与出版",
            "在会内出版物或平台刊布广告，审查内容与载体。",
            """
            [
              {"key":"advertiser","label":"广告主","type":"text","required":true,"title":true},
              {"key":"content","label":"广告内容","type":"textarea","required":true},
              {"key":"medium","label":"载体","type":"select","required":true,"options":["会刊","网站","社交媒体","线下活动"]},
              {"key":"period","label":"刊布期间","type":"text","required":true}
            ]
            """, "AD", 5, MatterApprovalMode.TargetChain, 50m, "刊布审查费 50 元。", null, true, 12);

        await Add("PUB-COOP", "对外合作协议", "对外与出版",
            "与外部机构签订合作协议，明确事项、期限与金额。",
            """
            [
              {"key":"partner","label":"对方机构","type":"text","required":true,"title":true},
              {"key":"subject","label":"合作事项","type":"textarea","required":true},
              {"key":"term","label":"期限","type":"text","required":true},
              {"key":"amount","label":"涉及金额（元）","type":"money","required":false}
            ]
            """, "COOP", 15, MatterApprovalMode.TargetChain, 0m, null, null, true, 13);

        await Add("PUB-GOV", "配合政府事务备案", "对外与出版",
            "依配合政府章，登记来文机关、事项与办理时限。",
            """
            [
              {"key":"agency","label":"来文机关","type":"text","required":true,"title":true},
              {"key":"subject","label":"事项","type":"textarea","required":true},
              {"key":"deadline","label":"要求时限","type":"date","required":false},
              {"key":"handler","label":"承办人","type":"text","required":true}
            ]
            """, "GOV", 5, MatterApprovalMode.Auto, 0m, null, null, true, 14);

        await Add("SEC-EMERG", "紧急状态宣布", "安全与应急",
            "遇重大事故、灾害或安全威胁时宣布紧急状态并采取必要措施。",
            """
            [
              {"key":"reason","label":"事由","type":"textarea","required":true,"title":true},
              {"key":"scope","label":"适用范围","type":"text","required":true},
              {"key":"period","label":"期限","type":"text","required":true},
              {"key":"measures","label":"措施","type":"textarea","required":true}
            ]
            """, "EMG", 1, MatterApprovalMode.TargetChain, 0m, null, null, false, 15);

        await Add("SEC-INCIDENT", "事故报告", "安全与应急",
            "事故发生后即时报告，登记经过、损失与先期处置。",
            """
            [
              {"key":"occurredAt","label":"发生时间","type":"date","required":true,"title":true},
              {"key":"place","label":"地点","type":"text","required":true},
              {"key":"process","label":"经过","type":"textarea","required":true},
              {"key":"loss","label":"损失","type":"textarea","required":true},
              {"key":"action","label":"先期处置","type":"textarea","required":true}
            ]
            """, "INC", 1, MatterApprovalMode.Auto, 0m, null, null, true, 16);

        await Add("ORG-ESTABLISH", "机关设立与变更", "组织与清算",
            "设立机关、调整层级或变更职责，报上级批准。",
            """
            [
              {"key":"name","label":"机关名称","type":"text","required":true,"title":true},
              {"key":"type","label":"机关类型","type":"select","required":true,"options":["工作局","工作委员会","秘书处","工作团","特别公署","部门","分支机构"]},
              {"key":"parent","label":"上级机关","type":"text","required":true},
              {"key":"duty","label":"职责","type":"textarea","required":true}
            ]
            """, "ORG", 10, MatterApprovalMode.TargetChain, 0m, null, null, false, 17);

        await Add("ORG-CORPS", "专项工作团组建", "组织与清算",
            "为专项任务组建临时工作团，明确任务、人数与期限。",
            """
            [
              {"key":"name","label":"工作团名称","type":"text","required":true,"title":true},
              {"key":"mission","label":"任务","type":"textarea","required":true},
              {"key":"headcount","label":"人数","type":"number","required":true},
              {"key":"term","label":"存续期限","type":"text","required":true}
            ]
            """, "CORPS", 7, MatterApprovalMode.TargetChain, 0m, null, null, false, 18);

        await Add("ORG-TERMINATE", "机构终止与清算", "组织与清算",
            "机构撤销、合并或终止，登记资产处置与债务清偿。",
            """
            [
              {"key":"orgUnit","label":"机构","type":"text","required":true,"title":true},
              {"key":"reason","label":"终止理由","type":"textarea","required":true},
              {"key":"assets","label":"资产处置","type":"textarea","required":true},
              {"key":"debts","label":"债务清偿","type":"textarea","required":true}
            ]
            """, "TERM", 30, MatterApprovalMode.TargetChain, 0m, null, null, true, 19);

        await Add("PLT-ACCESS", "数字平台接入", "平台与数字",
            "外部系统或工具申请接入平台，登记用途、数据范围与责任人。",
            """
            [
              {"key":"system","label":"系统名称","type":"text","required":true,"title":true},
              {"key":"purpose","label":"用途","type":"textarea","required":true},
              {"key":"dataScope","label":"数据范围","type":"textarea","required":true},
              {"key":"owner","label":"责任人","type":"text","required":true}
            ]
            """, "PLT", 5, MatterApprovalMode.TargetChain, 0m, null, null, false, 20);

        await Add("PLT-DATA", "数据导出与更正", "平台与数字",
            "导出本人或本机关数据，或申请更正错误记录。",
            """
            [
              {"key":"dataType","label":"数据类别","type":"select","required":true,"title":true,"options":["会员信息","表决记录","财务记录","文书档案","其它"]},
              {"key":"purpose","label":"用途","type":"textarea","required":true},
              {"key":"detail","label":"范围或更正内容","type":"textarea","required":true}
            ]
            """, "DATA", 3, MatterApprovalMode.TargetChain, 0m, null, null, false, 21);

        await Add("PLT-LOGO", "标识使用许可", "平台与数字",
            "申请在活动、出版物或外部渠道使用俱乐部标识。",
            """
            [
              {"key":"user","label":"使用人/单位","type":"text","required":true,"title":true},
              {"key":"scene","label":"使用场景","type":"textarea","required":true},
              {"key":"term","label":"使用期限","type":"text","required":true}
            ]
            """, "LOGO", 5, MatterApprovalMode.TargetChain, 0m, null, "LOGO", false, 22);

        await Add("PLT-TRAIN", "培训报名", "平台与数字",
            "会内培训与讲座报名，按人收取材料费。",
            """
            [
              {"key":"course","label":"课程","type":"text","required":true,"title":true},
              {"key":"session","label":"期次","type":"text","required":true},
              {"key":"name","label":"参加人","type":"text","required":true},
              {"key":"contact","label":"联系方式","type":"text","required":true}
            ]
            """, "TRN", 2, MatterApprovalMode.Auto, 20m, "材料费 20 元/人。", "TRN", false, 23);

        await Add("PLT-ISSUE", "平台故障报告", "平台与数字",
            "报告平台功能异常、数据错误或访问故障。",
            """
            [
              {"key":"symptom","label":"现象","type":"textarea","required":true,"title":true},
              {"key":"impact","label":"影响范围","type":"text","required":true},
              {"key":"occurredAt","label":"发生时间","type":"date","required":true}
            ]
            """, "ISS", 1, MatterApprovalMode.Auto, 0m, null, null, false, 24);

        await db.SaveChangesAsync(ct);
    }


    private async Task SeedCodeTablesAsync(CancellationToken ct)
    {
        var languages = new (int Code, string Label, string Description)[]
        {
            (5, "英文", "以英文书写者"),
            (6, "繁体中文", "以繁体字书写之现代中文"),
            (7, "葡萄牙文", "以葡萄牙文书写者"),
            (8, "简体中文文言文", "以简体字书写之文言文"),
            (9, "简体中文白话文", "以简体字书写之现代白话文")
        };
        var contents = new (int Code, string Label, string Description)[]
        {
            (15, "技术性文档", "规范、标准、手册、说明等技术文件"),
            (59, "篇幅较短之单篇文章", "独立成篇而篇幅较短者"),
            (17, "篇幅中长之单篇文章", "独立成篇而篇幅中等以上者"),
            (27, "综合文集", "题材不限之合集"),
            (61, "专题文集", "围绕单一主题之合集"),
            (42, "丛书", "同一系列之多册出版物")
        };

        db.CodeTableEntries.AddRange(languages.Select(x => new CodeTableEntry
        {
            TableType = CodeTableType.Language, Code = x.Code, Label = x.Label, Description = x.Description
        }));
        db.CodeTableEntries.AddRange(contents.Select(x => new CodeTableEntry
        {
            TableType = CodeTableType.Content, Code = x.Code, Label = x.Label, Description = x.Description
        }));
        await db.SaveChangesAsync(ct);
    }

    private async Task SeedCertificationAsync(CancellationToken ct)
    {
        var certification = new Certification
        {
            Code = "TYPESET",
            Name = "排版人员认证",
            Category = CertificationCategory.Typesetting,
            Basis = "令字〔2026〕第004号",
            Description = "俱乐部就排版、源文件校订与出版物格式等技术工作所发之能力证明。"
        };
        certification.Levels.Add(new CertificationLevel { Name = "初级", Rank = 1, ValidMonths = 36, PassScore = 96 });
        certification.Levels.Add(new CertificationLevel { Name = "中级", Rank = 2, PrerequisiteLevel = "初级", ValidMonths = 36, PassScore = 110 });
        certification.Levels.Add(new CertificationLevel { Name = "高级", Rank = 3, PrerequisiteLevel = "中级", ValidMonths = 36, PassScore = 128 });
        certification.Subjects.Add(new CertificationSubject { Name = "DRT 与 Dtex 基础", Description = "版式模型、源文件结构与编译流程。" });
        certification.Subjects.Add(new CertificationSubject { Name = "LaTeX 专项", Description = "宏包、模板、交叉引用与书版排版。" });

        db.Certifications.Add(certification);
        await db.SaveChangesAsync(ct);
    }

    private async Task SeedExamAsync(CancellationToken ct)
    {
        var paper = new ExamPaper
        {
            Title = "科技工作团认证考试（样卷）",
            Type = ExamType.TechCorps,
            DurationMinutes = 90,
            Status = ExamPaperStatus.Approved,
            ApprovedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            Basis = "依组织基本纲要第十章（第一百六十七条至第一百七十八条）"
        };

        var questions = ExamSeedData.TechCorpsPaper();
        foreach (var q in questions)
        {
            paper.Questions.Add(new ExamQuestion
            {
                Section = q.Section,
                Number = q.Number,
                Stem = q.Stem,
                OptionsJson = q.OptionsJson,
                Answer = q.Answer,
                Score = q.Score,
                ClozeGroup = q.ClozeGroup,
                Explanation = q.Explanation
            });
        }

        paper.TotalScore = (int)paper.Questions.Sum(q => q.Score);
        paper.PassScore = (int)Math.Ceiling(paper.TotalScore * 0.6m);

        db.ExamPapers.Add(paper);
        await db.SaveChangesAsync(ct);
    }

    private async Task SeedDemoBusinessAsync(
        IReadOnlyDictionary<string, OrgUnit> units, IReadOnlyDictionary<string, Member> members, CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        // 协赞表决：年度会费与收费项目调整
        var vote = new Vote
        {
            Title = "关于调整 2027 年度会费与收费项目之协赞",
            Description = "依议事规则，就 2027 年度会费标准及新增收费项目提请全体会员大会协赞。",
            Type = VoteType.Assent,
            Threshold = VoteThreshold.SimpleMajority,
            Scope = VoteScope.AllMembers,
            Deadline = now.AddDays(5),
            InitiatedByMemberId = members["bureau"].Id,
            RelatedType = "matter_type",
            RelatedId = null,
            TotalEligible = await db.Members.CountAsync(m => m.Status == MemberStatus.Active, ct)
        };
        vote.Options.Add(new VoteOption { Text = "赞成", Value = "yes", SortOrder = 1 });
        vote.Options.Add(new VoteOption { Text = "反对", Value = "no", SortOrder = 2 });
        vote.Options.Add(new VoteOption { Text = "弃权", Value = "abstain", SortOrder = 3 });
        db.Votes.Add(vote);

        // 通用事项演示：一件在审的证件申领、一件已受理的故障报告
        var cardType = await db.MatterTypes.FirstAsync(t => t.Code == "MB-CARD", ct);
        var issueType = await db.MatterTypes.FirstAsync(t => t.Code == "PLT-ISSUE", ct);

        var cardMatter = new Matter
        {
            Code = "MB-2026-0001",
            MatterTypeId = cardType.Id,
            Title = "会员证",
            ApplicantId = members["member"].Id,
            OrgUnitId = units["TECH_CORPS"].Id,
            FormData = """{"kind":"会员证","reason":"参加对外活动需出示会内证件","photoNote":""}""",
            Status = MatterStatus.Submitted,
            CurrentStep = 1,
            SubmittedAt = now,
            Deadline = now.AddDays(7)
        };
        db.Matters.Add(cardMatter);
        await db.SaveChangesAsync(ct);

        db.MatterSteps.Add(new MatterStep { MatterId = cardMatter.Id, Order = 1, OrgUnitId = units["TECH_CORPS"].Id });
        db.MatterSteps.Add(new MatterStep { MatterId = cardMatter.Id, Order = 2, OrgUnitId = units["BUREAU"].Id });
        db.MatterSteps.Add(new MatterStep { MatterId = cardMatter.Id, Order = 3, OrgUnitId = units["COMMITTEE"].Id });
        db.MatterEvents.Add(new MatterEvent
        {
            MatterId = cardMatter.Id, Action = "submitted",
            Detail = "提交会员证件申领，办理机关 科技工作团", ByMemberId = members["member"].Id
        });

        var issueMatter = new Matter
        {
            Code = "ISS-2026-0001",
            MatterTypeId = issueType.Id,
            Title = "文书列表偶发空白",
            ApplicantId = members["secretary"].Id,
            OrgUnitId = units["OPERATIONS"].Id,
            FormData = """{"symptom":"文书列表在筛选后偶发空白，刷新后恢复","impact":"仅影响展示，不影响数据","occurredAt":"2026-12-10"}""",
            Status = MatterStatus.Approved,
            CurrentStep = 0,
            SubmittedAt = now.AddDays(-1),
            Deadline = now.AddDays(1),
            FeeStatus = MatterFeeStatus.NotRequired
        };
        db.Matters.Add(issueMatter);
        await db.SaveChangesAsync(ct);
        db.MatterEvents.Add(new MatterEvent
        {
            MatterId = issueMatter.Id, Action = "submitted", Detail = "提交平台故障报告", ByMemberId = members["secretary"].Id
        });

        db.Proposals.Add(new Proposal
        {
            Code = "P-2026-0001",
            Title = "关于增设「电子出版物」内容类别代码之修正案",
            Body = "拟于《书籍号代码设置令》附表二增设代码 71「电子出版物」，适用于以电子载体发行之单行本。",
            Type = ProposalType.Amendment,
            Status = ProposalStatus.Review,
            ProposerId = members["tech"].Id,
            OrgUnitId = units["TECH_CORPS"].Id,
            RequiresAssent = true
        });

        db.Tickets.Add(new Ticket
        {
            Code = "T-2026-0001",
            Title = "文书上传后预览乱码",
            Description = "在中文字体路径下上传 PDF，预览页显示方框，下载原文正常。",
            SubmitterId = members["member"].Id,
            ReceiverOrgUnitId = units["OPERATIONS"].Id,
            Status = TicketStatus.Processing,
            Priority = TicketPriority.High,
            HandlerId = members["secretary"].Id,
            Deadline = now.AddDays(3),
            CreatedAt = now.AddDays(-1)
        });

        db.Tickets.Add(new Ticket
        {
            Code = "T-2026-0002",
            Title = "申请调取《通史》第二册改稿执行表",
            Description = "核校专员需比对第二册执行表与正文，请予调阅。",
            SubmitterId = members["arts"].Id,
            ReceiverOrgUnitId = units["SECRETARIAT"].Id,
            Status = TicketStatus.Submitted,
            Deadline = now.AddDays(7)
        });

        db.Meetings.Add(new Meeting
        {
            Title = "中央工作局第 12 次例会",
            Description = "议程：科技计划执行、排版认证考务、书籍号编定时限。",
            OrgUnitId = units["BUREAU"].Id,
            HostId = members["vice"].Id,
            Status = MeetingStatus.Scheduled,
            ScheduledAt = now.AddDays(2),
            Agenda = "一、科技计划里程碑；二、排版认证首考安排；三、书籍号编定时限之执行。"
        });

        var qualification = new Qualification
        {
            MemberId = members["member"].Id,
            Level = QualificationLevel.Small,
            Status = QualificationStatus.Approved,
            Experience = "入会十月，完成订单 12 单，好评率 96%。",
            Statement = "本人承诺接单资格仅限本人使用，不出借、不代接、不转接。",
            ReviewerId = members["bureau"].Id,
            ReviewedAt = now.AddDays(-10)
        };
        db.Qualifications.Add(qualification);

        db.EscortTasks.Add(new EscortTask
        {
            Code = TaskCodeRules.Generate(now, 1).Value!,
            Title = "《星海远征》深渊副本护航（三小时）",
            Game = "星海远征",
            Category = "副本护航",
            Description = "委托人需完成深渊十层通关，要求全程语音陪同。",
            ClientName = "委托人·甲",
            RequiredLevel = QualificationLevel.Small,
            Reward = 180m,
            Status = TaskStatus.Open,
            Deadline = now.AddDays(2),
            DispatcherId = members["bureau"].Id
        });

        db.FundingRequests.Add(new FundingRequest
        {
            Code = "F-2026-0001",
            ApplicantMemberId = members["tech"].Id,
            OrgUnitId = units["TECH_CORPS"].Id,
            Purpose = "排版认证首考之命题、印卷与线上考场保障",
            Amount = 3200m,
            AmountInWords = MoneyInWords.ToChinese(3200m),
            ItemsJson = "[{\"item\":\"命题与审题\",\"unitPrice\":1200,\"quantity\":1,\"subtotal\":1200},{\"item\":\"线上考场租赁\",\"unitPrice\":2000,\"quantity\":1,\"subtotal\":2000}]",
            Basis = "《基本纲要》第四十一章、第四十二章及第一百六十五条。",
            Status = FundingStatus.Submitted
        });

        db.BookNumbers.Add(new BookNumber
        {
            Number = BookNumberRules.Format(9, 15, 2026, 1).Value!,
            LanguageCode = 9,
            ContentCode = 15,
            Year = 2026,
            Serial = 1,
            Title = "Penumbra 语言规范书",
            Language = "简体中文白话文",
            Category = "技术性文档",
            WordCount = 180000,
            FirstPrintYear = 2026,
            ApplicantOrgUnitId = units["TECH_CORPS"].Id,
            ApplicantMemberId = members["tech"].Id,
            Deadline = now.AddDays(5)
        });

        db.BookNumbers.Add(new BookNumber
        {
            Number = BookNumberRules.Format(9, 42, 2026, 2).Value!,
            LanguageCode = 9,
            ContentCode = 42,
            Year = 2026,
            Serial = 2,
            Title = "中国通史（五册本）",
            Language = "简体中文白话文",
            Category = "丛书",
            WordCount = 1200000,
            FirstPrintYear = 2027,
            ApplicantOrgUnitId = units["HISTORY_AGENCY"].Id,
            ApplicantMemberId = members["arts"].Id,
            Deadline = now.AddDays(5)
        });

        db.DisciplineCases.Add(new DisciplineCase
        {
            Code = "D-2026-0001",
            Type = DisciplineType.Report,
            SubjectMemberId = members["member"].Id,
            ComplainantHandle = "匿名检举人",
            Summary = "被检举人在派单群中公开他人委托信息。",
            Evidence = "聊天记录截图两份，经核对与平台记录一致。",
            Status = DisciplineStatus.Closed,
            InvestigatorId = members["judge"].Id,
            SanctionType = SanctionType.Warning,
            Decision = "经调查属实，依处罚章给予警告，并责令删除相关信息。",
            DecisionBasis = "《基本纲要》第二十七章、第二十八章。",
            DecidedAt = now.AddDays(-5)
        });

        db.Notifications.Add(new Notification
        {
            MemberId = members["founder"].Id,
            Title = "欢迎使用枢衡",
            Content = "旧系统的 CGI 页面已全部由 ASP.NET Core 接口与 Vue 前端承接；制度文本、考试与书籍号模块已就绪。",
            Type = NotificationType.System,
            CreatedAt = now
        });

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedSettingsAsync(CancellationToken ct)
    {
        var settings = new Dictionary<string, string>
        {
            ["platform.name"] = "枢衡",
            ["platform.organization"] = "示例组织",
            ["registration.enabled"] = "true",
            ["vote.default_hours"] = GovernanceDefaults.VoteDurationHours.ToString(),
            ["vote.removal_hours"] = GovernanceDefaults.RemovalVoteDurationHours.ToString(),
            ["ticket.timeout_days"] = GovernanceDefaults.TicketTimeoutDays.ToString(),
            ["log.retention_months"] = GovernanceDefaults.LogRetentionMonths.ToString(),
            ["book.sla_workdays"] = GovernanceDefaults.BookNumberSlaWorkdays.ToString(),
            ["exam.retake_gap_days"] = ExamPolicy.RetakeGapDays.ToString(),
            ["installed_at"] = DateTime.UtcNow.ToString("O"),
            // 演示数据已占用编号，序列须同步推进，避免首单号冲突。
            ["seq:T-2026-"] = "2",
            ["seq:P-2026-"] = "1",
            ["seq:F-2026-"] = "1",
            ["seq:D-2026-"] = "1",
            ["seq:MB-2026-"] = "1",
            ["seq:ISS-2026-"] = "1"
        };

        foreach (var (key, value) in settings)
            db.Settings.Add(new Setting { Key = key, Value = value });

        await db.SaveChangesAsync(ct);
    }
}

