// ─────────────────────────────────────────────────────────────
// 文件：BookNumberRules.cs
// 说明：书籍号编码规则。校验语种/内容代码是否在代码表中，按“语种+内容+年度+序号”生成固定长度号码，并限制年度序号上限。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Globalization;

namespace Shuheng.Domain.Services;

/// <summary>
/// 书籍号编定规则（依《Dfrisc俱乐部书籍号代码设置令》第三条至第九条）。
/// 九位：语言类别一位 + 内容类别二位 + 连接号一位 + 年份二位 + 流水号三位。
/// </summary>
public static class BookNumberRules
{
    public const int Length = 9;
    public const int SerialMax = 999;

    public static DomainResult<string> Format(int languageCode, int contentCode, int year, int serial)
    {
        if (languageCode is < 0 or > 9)
            return DomainResult<string>.Fail("语言类别代码应为一位数字。");
        if (contentCode is < 10 or > 99)
            return DomainResult<string>.Fail("内容类别代码应为二位数字。");
        if (year is < 2000 or > 2099)
            return DomainResult<string>.Fail("年份应在 2000 至 2099 之间。");
        if (serial is < 1 or > SerialMax)
            return DomainResult<string>.Fail("流水号应在 1 至 999 之间。");

        var number = string.Create(CultureInfo.InvariantCulture,
            $"{languageCode}{contentCode:00}-{year % 100:00}{serial:000}");
        return DomainResult<string>.Success(number);
    }

    /// <summary>解析书籍号。拒绝字母、空格、全角符号与多余分隔符。</summary>
    public static DomainResult<BookNumberParts> TryParse(string? number)
    {
        if (string.IsNullOrWhiteSpace(number))
            return DomainResult<BookNumberParts>.Fail("书籍号不可为空。");

        var value = number.Trim();
        if (value.Length != Length)
            return DomainResult<BookNumberParts>.Fail("书籍号应为九位。");
        if (value[3] != '-')
            return DomainResult<BookNumberParts>.Fail("书籍号第四位应为连接号。");

        for (var i = 0; i < Length; i++)
        {
            if (i == 3) continue;
            if (value[i] is < '0' or > '9')
                return DomainResult<BookNumberParts>.Fail("书籍号除连接号外只能含数字。");
        }

        var language = value[0] - '0';
        var content = int.Parse(value.Substring(1, 2), CultureInfo.InvariantCulture);
        var yearTwo = int.Parse(value.Substring(4, 2), CultureInfo.InvariantCulture);
        var serial = int.Parse(value.Substring(6, 3), CultureInfo.InvariantCulture);

        // 二位年份映射到 2000—2099，与 Format 互逆。
        var year = 2000 + yearTwo;
        return DomainResult<BookNumberParts>.Success(new BookNumberParts(language, content, year, serial));
    }

    /// <summary>内容类别缺失时应报中央工作局指定代码，不得自行编印。</summary>
    public static DomainResult<string> EnsureCodesRegistered(
        int languageCode, int contentCode,
        IEnumerable<(int Code, bool IsLanguage)> registered)
    {
        var set = registered.ToHashSet();
        if (!set.Contains((languageCode, true)))
            return DomainResult<string>.Fail("语言类别代码未经登记，应报中央秘书处指定。");
        if (!set.Contains((contentCode, false)))
            return DomainResult<string>.Fail("内容类别代码未经登记，应报中央工作局指定。");
        return DomainResult<string>.Success("ok");
    }

    /// <summary>取下一个流水号；一号一书，作废之号不得复用。</summary>
    public static int NextSerial(IEnumerable<int> usedSerials)
    {
        var used = usedSerials.ToHashSet();
        for (var i = 1; i <= SerialMax; i++)
        {
            if (!used.Contains(i)) return i;
        }
        throw new InvalidOperationException("本年度该类别之流水号已用尽。");
    }
}

public readonly record struct BookNumberParts(int LanguageCode, int ContentCode, int Year, int Serial);

/// <summary>任务编号：RW-YYYYMMDD-001（依科工团考试简答题之口径）。</summary>
public static class TaskCodeRules
{
    public static DomainResult<string> Generate(string? date, string? seq)
    {
        if (string.IsNullOrWhiteSpace(date) || date.Length != 8 ||
            !DateTime.TryParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
            return DomainResult<string>.Fail("日期应为八位数字，形如 20261031。");

        if (!int.TryParse(seq, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ||
            number is < 1 or > 999)
            return DomainResult<string>.Fail("序号应为 1 至 999 之整数。");

        return DomainResult<string>.Success($"RW-{date}-{number:000}");
    }

    public static DomainResult<string> Generate(DateTime date, int seq) =>
        Generate(date.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            seq.ToString(CultureInfo.InvariantCulture));
}

/// <summary>人民币大写。资金申请表要求大写与小写并列。</summary>
public static class MoneyInWords
{
    private static readonly string[] Digits = ["零", "壹", "贰", "叁", "肆", "伍", "陆", "柒", "捌", "玖"];
    private static readonly string[] Units = ["", "拾", "佰", "仟"];

    public static string ToChinese(decimal amount)
    {
        if (amount < 0) return "负" + ToChinese(-amount);
        if (amount == 0) return "零元整";

        var yuan = (long)decimal.Truncate(amount);
        var cents = (int)Math.Round((amount - yuan) * 100, MidpointRounding.AwayFromZero);

        var builder = new System.Text.StringBuilder();
        if (yuan > 0)
        {
            builder.Append(ConvertSection(yuan));
            builder.Append('元');
        }

        if (cents == 0)
        {
            builder.Append('整');
        }
        else
        {
            var jiao = cents / 10;
            var fen = cents % 10;
            if (jiao > 0) builder.Append(Digits[jiao]).Append('角');
            else if (yuan > 0) builder.Append('零');
            if (fen > 0) builder.Append(Digits[fen]).Append('分');
        }

        return builder.ToString();
    }

    private static string ConvertSection(long value)
    {
        // 按 亿 / 万 / 个 三级分节；节间缺位补「零」，避免「壹亿万」之类的错读。
        var yi = value / 100_000_000;
        var wan = value / 10_000 % 10_000;
        var ge = value % 10_000;

        var sb = new System.Text.StringBuilder();
        if (yi > 0) sb.Append(ConvertFour(yi)).Append('亿');

        if (wan > 0)
        {
            if (sb.Length > 0 && wan < 1000) sb.Append('零');
            sb.Append(ConvertFour(wan)).Append('万');
        }
        else if (sb.Length > 0 && ge > 0)
        {
            sb.Append('零');
        }

        if (ge > 0)
        {
            if (sb.Length > 0 && ge < 1000 && wan > 0) sb.Append('零');
            sb.Append(ConvertFour(ge));
        }

        return sb.ToString();
    }

    private static string ConvertFour(long section)
    {
        var sb = new System.Text.StringBuilder();
        var zero = false;
        for (var i = 3; i >= 0; i--)
        {
            var digit = (int)(section / (long)Math.Pow(10, i) % 10);
            if (digit == 0)
            {
                if (sb.Length > 0) zero = true;
                continue;
            }
            if (zero)
            {
                sb.Append('零');
                zero = false;
            }
            sb.Append(Digits[digit]).Append(Units[i]);
        }
        return sb.ToString();
    }
}


