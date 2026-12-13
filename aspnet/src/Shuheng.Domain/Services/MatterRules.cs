// ─────────────────────────────────────────────────────────────
// 文件：MatterRules.cs
// 说明：事项规则。解析并校验表单 schema、生成审批链、计算办理时限和出证编号，保证事项引擎的配置在保存时就能发现错误。
// 维护：修改此处规则时，请同步复核权限边界、状态迁移与审计记录。
// ─────────────────────────────────────────────────────────────

using System.Text.Json;

namespace Shuheng.Domain.Services;

/// <summary>
/// 通用事项的表单校验与编号规则。事项类型以 JSON 描述字段，提交时按 schema 校验必填项，
/// 使新增事务无需改代码，也不会因前端绕过而缺件受理。
/// </summary>
public static class MatterRules
{
    private static readonly HashSet<string> FieldTypes =
        ["text", "textarea", "number", "money", "date", "select", "checkbox"];

    /// <summary>
    /// 校验事项类型的表单定义。定义一旦有误，发起页会渲染出坏表单，
    /// 因此在保存类型时就把结构、字段类型与重复键挡住。
    /// </summary>
    public static DomainResult ValidateSchema(string? schemaJson)
    {
        JsonDocument schema;
        try
        {
            schema = JsonDocument.Parse(string.IsNullOrWhiteSpace(schemaJson) ? "[]" : schemaJson);
        }
        catch (JsonException)
        {
            return DomainResult.Fail("表单定义不是合法 JSON。");
        }

        using (schema)
        {
            if (schema.RootElement.ValueKind != JsonValueKind.Array)
                return DomainResult.Fail("表单定义应为字段数组。");

            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var titleCount = 0;
            var index = 0;
            foreach (var field in schema.RootElement.EnumerateArray())
            {
                index++;
                if (field.ValueKind != JsonValueKind.Object)
                    return DomainResult.Fail($"第 {index} 个字段应为对象。");

                if (!field.TryGetProperty("key", out var keyProp) ||
                    keyProp.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(keyProp.GetString()))
                    return DomainResult.Fail($"第 {index} 个字段缺少 key。");

                var key = keyProp.GetString()!.Trim();
                if (!System.Text.RegularExpressions.Regex.IsMatch(key, "^[A-Za-z][A-Za-z0-9_]{0,39}$"))
                    return DomainResult.Fail($"字段 key「{key}」应以字母开头，只含字母、数字、下划线，最长 40 字符。");
                if (!keys.Add(key))
                    return DomainResult.Fail($"字段 key「{key}」重复。");

                if (!field.TryGetProperty("label", out var labelProp) ||
                    labelProp.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(labelProp.GetString()))
                    return DomainResult.Fail($"字段「{key}」缺少 label。");

                var type = field.TryGetProperty("type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String
                    ? typeProp.GetString()!.Trim().ToLowerInvariant()
                    : "text";
                if (!FieldTypes.Contains(type))
                    return DomainResult.Fail($"字段「{key}」的 type「{type}」不受支持。");

                if (type == "select")
                {
                    if (!field.TryGetProperty("options", out var options) ||
                        options.ValueKind != JsonValueKind.Array ||
                        options.GetArrayLength() == 0)
                        return DomainResult.Fail($"下拉字段「{key}」须提供非空 options。");
                    foreach (var option in options.EnumerateArray())
                        if (option.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(option.GetString()))
                            return DomainResult.Fail($"下拉字段「{key}」的选项必须是非空文本。");
                }

                if (field.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.True)
                    titleCount++;
            }

            if (titleCount > 1)
                return DomainResult.Fail("只能有一个字段标记 title，用于生成事项标题。");
            if (index > 60)
                return DomainResult.Fail("表单字段不应超过 60 个。");
        }

        return DomainResult.Success();
    }

    public static DomainResult ValidateForm(string? schemaJson, string? dataJson)
    {
        JsonDocument schema;
        JsonDocument data;
        try
        {
            schema = JsonDocument.Parse(string.IsNullOrWhiteSpace(schemaJson) ? "[]" : schemaJson);
            data = JsonDocument.Parse(string.IsNullOrWhiteSpace(dataJson) ? "{}" : dataJson);
        }
        catch (JsonException)
        {
            return DomainResult.Fail("表单定义或提交内容不是合法 JSON。");
        }

        using (schema)
        using (data)
        {
            if (schema.RootElement.ValueKind != JsonValueKind.Array)
                return DomainResult.Fail("表单定义应为字段数组。");
            if (data.RootElement.ValueKind != JsonValueKind.Object)
                return DomainResult.Fail("提交内容应为键值对象。");

            foreach (var field in schema.RootElement.EnumerateArray())
            {
                if (!field.TryGetProperty("key", out var keyProp)) continue;
                var key = keyProp.GetString();
                if (string.IsNullOrWhiteSpace(key)) continue;

                var required = field.TryGetProperty("required", out var req) && req.ValueKind == JsonValueKind.True;
                if (!required) continue;

                if (!data.RootElement.TryGetProperty(key, out var value) || IsEmpty(value))
                {
                    var label = field.TryGetProperty("label", out var l) ? l.GetString() : key;
                    return DomainResult.Fail($"「{label}」为必填项。");
                }
            }
        }

        return DomainResult.Success();
    }

    private static bool IsEmpty(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => true,
        JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()),
        JsonValueKind.Array => value.GetArrayLength() == 0,
        _ => false
    };

    /// <summary>把表单数据压成一句摘要，作为事项标题的默认值。</summary>
    public static string Summarize(string? schemaJson, string? dataJson, int maxLength = 80)
    {
        try
        {
            using var schema = JsonDocument.Parse(string.IsNullOrWhiteSpace(schemaJson) ? "[]" : schemaJson);
            using var data = JsonDocument.Parse(string.IsNullOrWhiteSpace(dataJson) ? "{}" : dataJson);
            if (data.RootElement.ValueKind != JsonValueKind.Object) return "";

            foreach (var field in schema.RootElement.EnumerateArray())
            {
                if (!field.TryGetProperty("key", out var keyProp)) continue;
                var key = keyProp.GetString();
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (!data.RootElement.TryGetProperty(key, out var value)) continue;
                var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (!field.TryGetProperty("title", out var isTitle) || isTitle.ValueKind != JsonValueKind.True) continue;

                return text.Length > maxLength ? text[..maxLength] : text;
            }
        }
        catch (JsonException)
        {
            return "";
        }

        return "";
    }
}


