using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Xmcp;

/// <summary>
/// Logic thuần (KHÔNG tham chiếu AutoCAD) của đường ghi, để kiểm thử không cần AutoCAD: vân tay cấu hình, bản tóm kế hoạch,
/// phân tích handle, sửa chữ MText không đụng mã định dạng, đọc tham số chặt chẽ.
/// </summary>
public static class Pure
{
    /// <summary>Sắp khoá để cùng nội dung luôn cho cùng chuỗi, bất kể thứ tự client gửi.</summary>
    public static JsonNode? Canonical(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new KeyValuePair<string, JsonNode?>(p.Key, Canonical(p.Value)))),
        JsonArray a => new JsonArray(a.Select(Canonical).ToArray()),
        null => null,
        _ => node.DeepClone(),
    };

    /// <summary>Vân tay của yêu cầu: lệnh + tài liệu + cấu hình (bỏ dryRun), độc lập thứ tự khoá.</summary>
    public static string Fingerprint(string command, JsonObject config, string document)
    {
        var copy = (JsonObject)Canonical(config)!;
        copy.Remove("dryRun");
        return Sha256(command + "\n" + document + "\n" + copy.ToJsonString());
    }

    /// <summary>Đọc thân yêu cầu thành đối tượng JSON; khoá trùng (ở mọi cấp) là lỗi JsonException, không để lọt tới lúc truy cập.</summary>
    public static JsonObject? ParseObject(string json) =>
        JsonNode.Parse(json, documentOptions: new System.Text.Json.JsonDocumentOptions { AllowDuplicateProperties = false }) as JsonObject;

    public static string Sha256(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Bản tóm kế hoạch: cùng danh sách dòng (cùng thứ tự) thì cùng bản tóm.</summary>
    public static string PlanDigest(IEnumerable<string> lines) => Sha256(string.Join('\n', lines));

    /// <summary>Handle hợp lệ: 1–16 chữ số hex, không tiền tố, dương và vừa Int64. Trả dạng chuẩn (chữ hoa, bỏ số 0 đầu).</summary>
    public static bool TryParseHandle(string? text, out long value, out string canonical)
    {
        value = 0;
        canonical = "";
        var t = text?.Trim() ?? "";
        if (t.Length is 0 or > 16 || !t.All(Uri.IsHexDigit)
            || !long.TryParse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value) || value <= 0)
        {
            return false;
        }

        canonical = value.ToString("X", CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>
    /// Thay chuỗi trong nội dung MText CHỈ ở các đoạn chữ thuần: mã định dạng (\P, \A1;, \H2.5x;, \f…;, nhóm { }) giữ nguyên.
    /// Chuỗi tìm không bao giờ khớp xuyên qua mã.
    /// </summary>
    public static string ReplaceInMText(string contents, string find, string replace, out int count)
    {
        var output = new StringBuilder();
        var segment = new StringBuilder();
        var total = 0;

        void Flush()
        {
            if (segment.Length == 0)
            {
                return;
            }

            var text = segment.ToString();
            var hits = Occurrences(text, find);
            if (hits > 0)
            {
                total += hits;
                text = text.Replace(find, replace, StringComparison.Ordinal);
            }

            output.Append(text);
            segment.Clear();
        }

        var i = 0;
        while (i < contents.Length)
        {
            var ch = contents[i];
            if (ch is '{' or '}')
            {
                Flush();
                output.Append(ch);
                i++;
            }
            else if (ch == '\\' && i + 1 < contents.Length)
            {
                Flush();
                var next = contents[i + 1];
                if ("AaCcFfHhQqTtWwSs".Contains(next))
                {
                    var semi = contents.IndexOf(';', i + 2);
                    var stop = semi < 0 ? contents.Length : semi + 1;
                    output.Append(contents, i, stop - i);
                    i = stop;
                }
                else
                {
                    output.Append(ch).Append(next); // \P \L \O \~ \\ \{ \} …
                    i += 2;
                }
            }
            else
            {
                segment.Append(ch);
                i++;
            }
        }

        Flush();
        count = total;
        return output.ToString();
    }

    public static bool HasFormatChars(string text) => text.IndexOfAny(['\\', '{', '}']) >= 0;

    private static int Occurrences(string text, string find)
    {
        var n = 0;
        for (var at = text.IndexOf(find, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(find, at + find.Length, StringComparison.Ordinal))
        {
            n++;
        }

        return n;
    }

    // ---- đọc tham số CHẶT: khoá có mặt mà sai kiểu là lỗi, không âm thầm đổi thành mặc định ----

    public static string? GetInt(JsonObject config, string key, out int? value)
    {
        value = null;
        if (!config.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue v && v.TryGetValue<int>(out var n))
        {
            value = n;
            return null;
        }

        return $"E-ARGS: {key} phải là số nguyên";
    }

    /// <summary>Số thực HỮU HẠN (từ chối NaN/Infinity và chuỗi); khoá vắng thì value = null.</summary>
    public static string? GetDouble(JsonObject config, string key, out double? value)
    {
        value = null;
        if (!config.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d))
        {
            value = d;
            return null;
        }

        return $"E-ARGS: {key} phải là số hữu hạn";
    }

    /// <summary>
    /// Tên block của kho MEP: Hệ-PK-Loại-Cỡ hoặc Hệ-ONG-Cỡ (hệ OG, NN, OD). Chỉ chữ, số, '-', '.', '_'; không đường dẫn,
    /// không khoảng trắng. Kiểm hình dạng ở đây; có thật trong kho hay không thì do add-in tra KHO-BLOCK-MEP.dwg.
    /// </summary>
    public static bool IsKhoBlockName(string? name) =>
        name is { Length: > 0 and <= 80 } && KhoName.IsMatch(name);

    private static readonly System.Text.RegularExpressions.Regex KhoName =
        new(@"^(OG|NN|OD)-(PK|ONG)-[A-Za-z0-9][A-Za-z0-9._-]*\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static string? GetBool(JsonObject config, string key, out bool? value)
    {
        value = null;
        if (!config.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue v && v.TryGetValue<bool>(out var b))
        {
            value = b;
            return null;
        }

        return $"E-ARGS: {key} phải là true hoặc false";
    }

    public static string? GetString(JsonObject config, string key, out string? value)
    {
        value = null;
        if (!config.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }

        if (node is JsonValue v && v.TryGetValue<string>(out var s))
        {
            value = s;
            return null;
        }

        return $"E-ARGS: {key} phải là chuỗi";
    }
}
