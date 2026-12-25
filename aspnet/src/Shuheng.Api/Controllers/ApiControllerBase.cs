// ─────────────────────────────────────────────────────────────
// 文件：ApiControllerBase.cs
// 说明：API 控制器公共基类与通用 DTO。提供统一路由前缀、登录要求、客户端 IP/UA、403 响应和分页参数归一化；Labels 负责把领域枚举转换成界面中文文案。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shuheng.Api.Auth;

namespace Shuheng.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
/// <summary>
/// API 控制器公共基类与通用 DTO。提供统一路由前缀、登录要求、客户端 IP/UA、403 响应和分页参数归一化；Labels 负责把领域枚举转换成界面中文文案。
/// </summary>
public abstract class ApiControllerBase : ControllerBase
{
    protected string ClientIp => HttpContext.Connection.RemoteIpAddress?.ToString() ?? "";
    protected string ClientAgent => Request.Headers.UserAgent.ToString();

    protected ObjectResult Forbidden(string message) =>
        StatusCode(StatusCodes.Status403Forbidden, new { title = "无权办理", status = 403, detail = message });
}

/// <summary>统一分页返回。Pages 由总数和页大小实时计算，前端不需要自己算总页数。</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int Pages => PageSize <= 0 ? 0 : (int)Math.Ceiling((double)Total / PageSize);
}

/// <summary>分页参数归一化。页码至少为 1，页大小限制在 1–200，避免负数或超大页拖垮查询。</summary>
public static class Paging
{
    public const int MaxPageSize = 200;

    public static (int Skip, int Take, int Page, int Size) Normalize(int page, int pageSize)
    {
        var size = Math.Clamp(pageSize <= 0 ? 20 : pageSize, 1, MaxPageSize);
        var current = Math.Clamp(page, 1, int.MaxValue / size);
        return ((current - 1) * size, size, current, size);
    }
}

/// <summary>上抛给前端的状态文案，供按钮与徽章直接使用。</summary>
public sealed record StatusDto(string Code, string Label);

/// <summary>
/// 领域枚举到中文文案的统一映射。前端优先使用接口返回的 label；
/// 新增枚举值时必须在此补充，否则界面会回退显示英文枚举名。
/// </summary>
public static class Labels
{
    public static string Of(Enum value) => value switch
    {
        Domain.MemberStatus.Pending => "待审批",
        Domain.MemberStatus.Active => "在册",
        Domain.MemberStatus.Suspended => "停权",
        Domain.MemberStatus.Banned => "封禁",
        Domain.MemberStatus.Expelled => "除名",
        Domain.MemberStatus.Deleted => "注销",

        Domain.MemberCategory.Client => "普通会员",
        Domain.MemberCategory.Escort => "护航人员",
        Domain.MemberCategory.Institutional => "机构成员",

        Domain.VoteStatus.Draft => "草拟",
        Domain.VoteStatus.Active => "表决中",
        Domain.VoteStatus.Closed => "已结束",
        Domain.VoteStatus.Cancelled => "已撤销",

        Domain.ProposalStatus.Draft => "草拟",
        Domain.ProposalStatus.Review => "审议中",
        Domain.ProposalStatus.Voting => "表决中",
        Domain.ProposalStatus.Adopted => "已通过",
        Domain.ProposalStatus.Rejected => "未通过",
        Domain.ProposalStatus.Withdrawn => "已撤回",

        Domain.TicketStatus.Submitted => "已提交",
        Domain.TicketStatus.Accepted => "已受理",
        Domain.TicketStatus.Processing => "办理中",
        Domain.TicketStatus.Resolved => "已解决",
        Domain.TicketStatus.Closed => "已关闭",
        Domain.TicketStatus.Rejected => "不予受理",
        Domain.TicketStatus.Expired => "已逾期",

        Domain.ExamSessionStatus.Scheduled => "待开考",
        Domain.ExamSessionStatus.Ongoing => "考试中",
        Domain.ExamSessionStatus.Grading => "评卷中",
        Domain.ExamSessionStatus.Published => "已公布",
        Domain.ExamSessionStatus.Cancelled => "已取消",

        Domain.FundingStatus.Draft => "草拟",
        Domain.FundingStatus.Submitted => "已提交",
        Domain.FundingStatus.OrgApproved => "机关已核",
        Domain.FundingStatus.CommitteeApproved => "工委会已议",
        Domain.FundingStatus.Approved => "已批准",
        Domain.FundingStatus.Rejected => "已驳回",
        Domain.FundingStatus.Paid => "已付款",
        Domain.FundingStatus.Withdrawn => "已撤回",

        Domain.TaskStatus.Open => "待接单",
        Domain.TaskStatus.Assigned => "已派单",
        Domain.TaskStatus.InProgress => "进行中",
        Domain.TaskStatus.Submitted => "待验收",
        Domain.TaskStatus.Accepted => "已验收",
        Domain.TaskStatus.Disputed => "有争议",
        Domain.TaskStatus.Cancelled => "已取消",
        Domain.TaskStatus.Expired => "已逾期",

        Domain.DisciplineStatus.Filed => "已立案",
        Domain.DisciplineStatus.Investigating => "调查中",
        Domain.DisciplineStatus.Hearing => "听证中",
        Domain.DisciplineStatus.Decided => "已决定",
        Domain.DisciplineStatus.Appealed => "已申诉",
        Domain.DisciplineStatus.Closed => "已结案",
        Domain.DisciplineStatus.PreliminaryReview => "初步审查",
        Domain.DisciplineStatus.Accepted => "已受理",
        Domain.DisciplineStatus.Indicted => "已起诉",
        Domain.DisciplineStatus.Trial => "审判中",
        Domain.DisciplineStatus.Retrial => "再审中",
        Domain.DisciplineStatus.Executing => "执行中",
        Domain.DisciplineStatus.Rejected => "不予受理",
        Domain.DisciplineStatus.NoViolation => "无违规",
        Domain.DisciplineStatus.Pardoned => "已赦免",

        Domain.ApplicationStatus.Submitted => "已提交",
        Domain.ApplicationStatus.Pending => "审批中",
        Domain.ApplicationStatus.Approved => "已通过",
        Domain.ApplicationStatus.Rejected => "已驳回",
        Domain.ApplicationStatus.Cancelled => "已撤回",

        Domain.ApprovalDecision.Pending => "待审",
        Domain.ApprovalDecision.Approved => "通过",
        Domain.ApprovalDecision.Rejected => "驳回",
        Domain.ApprovalDecision.Skipped => "跳过",

        Domain.QualificationStatus.Pending => "待审",
        Domain.QualificationStatus.Approved => "已核准",
        Domain.QualificationStatus.Rejected => "已驳回",
        Domain.QualificationStatus.Suspended => "暂停",
        Domain.QualificationStatus.Revoked => "已撤销",

        Domain.BookNumberStatus.Allocated => "已编定",
        Domain.BookNumberStatus.Printed => "已编印",
        Domain.BookNumberStatus.Voided => "已作废",

        Domain.RegistrationStatus.Registered => "已报名",
        Domain.RegistrationStatus.Approved => "已核准",
        Domain.RegistrationStatus.Rejected => "已驳回",
        Domain.RegistrationStatus.Admitted => "已发证",
        Domain.RegistrationStatus.NoShow => "缺考",

        Domain.AttemptStatus.InProgress => "答题中",
        Domain.AttemptStatus.Submitted => "已交卷",
        Domain.AttemptStatus.Graded => "已评卷",

        Domain.ExamPaperStatus.Draft => "草拟",
        Domain.ExamPaperStatus.Approved => "已审定",
        Domain.ExamPaperStatus.Retired => "已停用",

        Domain.ElectionStatus.Preparation => "筹备",
        Domain.ElectionStatus.Candidates => "提名中",
        Domain.ElectionStatus.Voting => "投票中",
        Domain.ElectionStatus.Completed => "已完成",
        Domain.ElectionStatus.Cancelled => "已取消",

        Domain.MeetingStatus.Scheduled => "待召开",
        Domain.MeetingStatus.Active => "进行中",
        Domain.MeetingStatus.Ended => "已结束",

        Domain.MatterStatus.Draft => "草拟",
        Domain.MatterStatus.Submitted => "已受理",
        Domain.MatterStatus.InReview => "审批中",
        Domain.MatterStatus.Approved => "已批准",
        Domain.MatterStatus.Rejected => "已驳回",
        Domain.MatterStatus.Completed => "已办结",
        Domain.MatterStatus.Cancelled => "已撤销",
        Domain.MatterStatus.Archived => "已归档",

        Domain.MatterFeeStatus.NotRequired => "不收费",
        Domain.MatterFeeStatus.Unpaid => "待缴费",
        Domain.MatterFeeStatus.Paid => "已缴费",
        Domain.MatterFeeStatus.Waived => "已免收",

        _ => value.ToString()
    };
}

