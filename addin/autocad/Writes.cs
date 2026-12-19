using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Xmcp;

/// <summary>
/// Lệnh GHI có kiểm soát. Luật (khớp hợp đồng của hub, K-07): mặc định dryRun (chỉ tính, không ghi, cấp previewToken);
/// ghi thật cần previewToken còn hạn 10 phút, dùng MỘT lần, khớp lệnh + cấu hình + tài liệu của lần xem trước, VÀ
/// kế hoạch tính lại lúc ghi phải trùng bản tóm lúc xem trước (bản vẽ đổi giữa hai lần thì E-PREVIEW-CHANGED, chưa ghi gì).
/// Token bị tiêu thụ trước khi ghi nên không bao giờ chạy hai lần. Mọi hàm chạy trên luồng chính (qua MainThread).
/// </summary>
public static class Writes
{
    private const int MaxChanges = 5000;
    private const int DefaultChanges = 1000;
    private const int MaxIdsReturned = 200;
    private const int MaxMessages = 20;
    private const int MaxPreviews = 256;
    private static readonly TimeSpan TokenLife = TimeSpan.FromMinutes(10);
    private static readonly ConcurrentDictionary<string, Preview> Previews = new();

    private sealed record Preview(string Fingerprint, string Digest, DateTime Expires);

    public static readonly (string Name, string Description, JsonObject Schema)[] Catalog =
    [
        (
            "layer_create",
            "Tạo layer mới (không đổi layer đã có)",
            Schema(("name", "string"), ("colorIndex", "integer"))),
        (
            "text_replace",
            "Thay chuỗi trong TEXT/MTEXT của không gian mô hình; MText chỉ sửa ở đoạn chữ thuần (mã định dạng giữ nguyên); bỏ qua layer khoá",
            Schema(("find", "string"), ("replace", "string"), ("maxChanges", "integer"))),
        (
            "layer_set",
            "Đổi trạng thái layer ĐÃ CÓ (tắt/đóng băng/khoá/màu); không tạo, không xoá, không đụng layer xref",
            Schema(("name", "string"), ("isOff", "boolean"), ("isFrozen", "boolean"), ("isLocked", "boolean"), ("colorIndex", "integer"))),
        (
            "entity_delete",
            "Xoá phần tử theo handle (tối đa 500) trong không gian mô hình/layout; từ chối nếu handle không thấy, nằm trong định nghĩa block hay ở layer khoá",
            Schema(("handles", "array"))),
        (
            "block_insert",
            "Chèn block từ kho block MEP (tên Hệ-PK-Loại-Cỡ / Hệ-ONG-Cỡ, tra bằng cad_block_catalog) vào không gian mô hình tại x,y; "
            + "nhập định nghĩa từ KHO-BLOCK-MEP.dwg nếu bản vẽ chưa có; đặt trên layer cùng tên block (tạo nếu chưa có); từ chối layer khoá",
            Schema(("name", "string"), ("x", "number"), ("y", "number"), ("rotationDeg", "number"), ("scale", "number"), ("layer", "string"), ("colorIndex", "integer"))),
    ];

    private static JsonObject Schema(params (string Name, string Type)[] fields)
    {
        var props = new JsonObject();
        foreach (var (name, type) in fields)
        {
            props[name] = type == "array"
                ? new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } }
                : new JsonObject { ["type"] = type };
        }

        return new JsonObject { ["type"] = "object", ["properties"] = props };
    }

    public static JsonNode Run(JsonObject input)
    {
        var command = input["command"] is JsonValue c && c.TryGetValue<string>(out var s) ? s : null;
        if (command is null || !Catalog.Any(x => x.Name == command))
        {
            throw new ApiException(400, $"Lệnh ghi không xác định. Hợp lệ: {string.Join(", ", Catalog.Select(x => x.Name))}");
        }

        var config = input["config"] as JsonObject ?? new JsonObject();
        var dryRun = !(config["dryRun"] is JsonValue d && d.TryGetValue<bool>(out var flag) && !flag);
        string? documentId = input["documentId"] is JsonValue di && di.TryGetValue<string>(out var id) ? id : null;
        var doc = Queries.FindDocument(documentId);
        if (!doc.Editor.IsQuiescent)
        {
            // Idle vẫn nổ khi người dùng đang giữa một lệnh: không xen vào, không tiêu thụ token.
            return Failure("E-BUSY: AutoCAD đang chạy lệnh khác; hoàn tất hoặc huỷ lệnh rồi thử lại");
        }

        var fingerprint = Pure.Fingerprint(command, config, doc.Name);

        if (dryRun)
        {
            PurgeExpired();
            if (Previews.Count >= MaxPreviews)
            {
                return Failure($"E-PREVIEW-CAPACITY: đã có {MaxPreviews} bản xem trước chưa dùng; dùng hoặc chờ hết hạn rồi thử lại");
            }

            var plan = Execute(command, config, doc, commit: false, expectedDigest: null);
            if (plan["success"]?.GetValue<bool>() != true)
            {
                return plan; // kế hoạch lỗi thì không cấp token
            }

            var digest = plan["_digest"]!.GetValue<string>();
            plan.Remove("_digest");
            var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            Previews[token] = new Preview(fingerprint, digest, DateTime.UtcNow + TokenLife);
            plan["previewToken"] = token;
            return plan;
        }

        var presented = input["previewToken"] is JsonValue t && t.TryGetValue<string>(out var tk) ? tk : null;
        if (string.IsNullOrEmpty(presented) || documentId is null)
        {
            return Failure("E-PREVIEW-REQUIRED: Ghi cần previewToken và documentId từ lần xem trước");
        }

        // Tiêu thụ token TRƯỚC khi ghi: kể cả ghi lỗi giữa chừng, token không dùng lại được.
        if (!Previews.TryRemove(presented, out var preview) || preview.Expires < DateTime.UtcNow)
        {
            return Failure("E-PREVIEW-INVALID: previewToken không có, đã dùng hoặc hết hạn (10 phút)");
        }

        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(preview.Fingerprint), Encoding.UTF8.GetBytes(fingerprint)))
        {
            return Failure("E-PREVIEW-MISMATCH: lệnh, cấu hình hoặc tài liệu khác với lần xem trước");
        }

        var result = Execute(command, config, doc, commit: true, expectedDigest: preview.Digest);
        result.Remove("_digest");
        return result;
    }

    private static void PurgeExpired()
    {
        foreach (var (key, value) in Previews)
        {
            if (value.Expires < DateTime.UtcNow)
            {
                Previews.TryRemove(key, out _);
            }
        }
    }

    private static JsonObject Failure(string error) => new()
    {
        ["success"] = false,
        ["partialSuccess"] = false,
        ["errors"] = new JsonArray(error),
    };

    private static JsonObject Execute(string command, JsonObject config, Document doc, bool commit, string? expectedDigest)
    {
        using (commit ? doc.LockDocument() : null)
        using (var tr = commit ? doc.Database.TransactionManager.StartTransaction()
                               : doc.Database.TransactionManager.StartOpenCloseTransaction())
        {
            var db = doc.Database;
            JsonObject result;
            try
            {
                result = command switch
                {
                    "layer_create" => LayerCreate(config, db, tr, commit, expectedDigest),
                    "layer_set" => LayerSet(config, db, tr, commit, expectedDigest),
                    "entity_delete" => EntityDelete(config, db, tr, commit, expectedDigest),
                    "block_insert" => BlockInsert(config, db, tr, commit, expectedDigest),
                    _ => TextReplace(config, db, tr, commit, expectedDigest),
                };
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                // AutoCAD từ chối (layer hiện hành, đối tượng đang dùng…): giao dịch tự huỷ khi Dispose.
                result = Failure("E-AUTOCAD: " + ex.ErrorStatus);
            }

            if (commit && result["success"]?.GetValue<bool>() == true)
            {
                tr.Commit(); // lỗi thì Dispose huỷ cả giao dịch: không ghi dở
            }

            result["documentId"] = doc.Name;
            result["dryRun"] = !commit;
            return result;
        }
    }

    private static JsonObject Done(string summary, int affected, IEnumerable<string> ids, string digest, IEnumerable<string>? messages = null)
    {
        var result = new JsonObject
        {
            ["success"] = true,
            ["partialSuccess"] = false,
            ["summary"] = summary,
            ["affectedCount"] = affected,
            ["changedIds"] = new JsonArray(ids.Take(MaxIdsReturned).Select(i => (JsonNode)JsonValue.Create(i)!).ToArray()),
            ["errors"] = new JsonArray(),
            ["_digest"] = digest,
        };
        var notes = (messages ?? []).Take(MaxMessages).Select(m => (JsonNode)JsonValue.Create(m)!).ToArray();
        if (notes.Length > 0)
        {
            result["messages"] = new JsonArray(notes);
        }

        return result;
    }

    /// <summary>Lúc ghi, kế hoạch tính lại phải trùng bản tóm của lần xem trước; khác thì dừng, chưa đổi gì.</summary>
    private static JsonObject? Changed(string digest, string? expected) =>
        expected is not null && !string.Equals(digest, expected, StringComparison.Ordinal)
            ? Failure("E-PREVIEW-CHANGED: bản vẽ đã đổi từ lúc xem trước (tập phần tử/trạng thái khác); xem trước lại. Chưa ghi gì")
            : null;

    private static JsonObject LayerCreate(JsonObject config, Database db, Transaction tr, bool commit, string? expected)
    {
        var error = new[] { Pure.GetString(config, "name", out var rawName), Pure.GetInt(config, "colorIndex", out var colorValue) }
            .FirstOrDefault(e => e is not null);
        if (error is not null)
        {
            return Failure(error);
        }

        var name = rawName?.Trim() ?? "";
        if (name.Length is 0 or > 255)
        {
            return Failure("E-LAYER-NAME: name bắt buộc, tối đa 255 ký tự");
        }

        try
        {
            SymbolUtilityServices.ValidateSymbolName(name, false);
        }
        catch (Autodesk.AutoCAD.Runtime.Exception)
        {
            return Failure("E-LAYER-NAME: tên layer chứa ký tự không hợp lệ");
        }

        var color = colorValue ?? 7;
        if (color is < 1 or > 255)
        {
            return Failure("E-LAYER-COLOR: colorIndex phải từ 1 đến 255");
        }

        var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        if (table.Has(name))
        {
            return Failure($"E-LAYER-EXISTS: layer \"{name}\" đã có; lệnh này không sửa layer đã có");
        }

        var digest = Pure.PlanDigest([$"create:{name.ToUpperInvariant()}:{color}"]);
        if (Changed(digest, expected) is { } changed)
        {
            return changed;
        }

        if (!commit)
        {
            return Done($"Sẽ tạo layer \"{name}\" (màu {color})", 1, [], digest);
        }

        table.UpgradeOpen();
        var record = new LayerTableRecord { Name = name, Color = Color.FromColorIndex(ColorMethod.ByAci, (short)color) };
        table.Add(record);
        tr.AddNewlyCreatedDBObject(record, true);
        return Done($"Đã tạo layer \"{name}\" (màu {color})", 1, [record.Handle.ToString()], digest);
    }

    private const string KhoFileName = "KHO-BLOCK-MEP.dwg";

    /// <summary>Mở KHO-BLOCK-MEP.dwg chỉ đọc và tìm block <paramref name="name"/>. Gọi <c>Dispose</c> trên Db khi xong.</summary>
    private static (Database? Db, ObjectId Id, string? Error) OpenKho(string khoPath, string name)
    {
        var src = new Database(false, true);
        try
        {
            src.ReadDwgFile(khoPath, FileOpenMode.OpenForReadAndAllShare, true, "");
            using var st = src.TransactionManager.StartOpenCloseTransaction();
            var sbt = (BlockTable)st.GetObject(src.BlockTableId, OpenMode.ForRead);
            if (!sbt.Has(name))
            {
                src.Dispose();
                return (null, ObjectId.Null, $"E-BLOCK-NOT-IN-KHO: kho không có block \"{name}\" (tra cad_block_catalog)");
            }

            return (src, sbt[name], null);
        }
        catch (Autodesk.AutoCAD.Runtime.Exception ex)
        {
            src.Dispose();
            return (null, ObjectId.Null, "E-KHO-READ: không đọc được kho block: " + ex.ErrorStatus);
        }
    }

    private static string Num(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static JsonObject BlockInsert(JsonObject config, Database db, Transaction tr, bool commit, string? expected)
    {
        var error = new[]
        {
            Pure.GetString(config, "name", out var rawName),
            Pure.GetString(config, "khoPath", out var khoPath),
            Pure.GetString(config, "layer", out var rawLayer),
            Pure.GetDouble(config, "x", out var xv),
            Pure.GetDouble(config, "y", out var yv),
            Pure.GetDouble(config, "rotationDeg", out var rotv),
            Pure.GetDouble(config, "scale", out var scalev),
            Pure.GetInt(config, "colorIndex", out var colorv),
        }.FirstOrDefault(e => e is not null);
        if (error is not null)
        {
            return Failure(error);
        }

        var name = rawName?.Trim();
        if (!Pure.IsKhoBlockName(name))
        {
            return Failure("E-BLOCK-NAME: name là tên block của kho MEP, dạng Hệ-PK-Loại-Cỡ hoặc Hệ-ONG-Cỡ (hệ OG, NN, OD)");
        }

        if (xv is null || yv is null)
        {
            return Failure("E-ARGS: x và y (toạ độ điểm chèn) bắt buộc");
        }

        var (x, y, rotation, scale, color) = (xv.Value, yv.Value, rotv ?? 0.0, scalev ?? 1.0, colorv ?? 7);
        if (Math.Abs(x) > 1e9 || Math.Abs(y) > 1e9)
        {
            return Failure("E-ARGS: x, y vượt giới hạn ±1e9");
        }

        if (rotation is < -360 or > 360)
        {
            return Failure("E-ARGS: rotationDeg phải trong [-360, 360]");
        }

        if (scale is <= 0 or > 1000)
        {
            return Failure("E-ARGS: scale phải trong (0, 1000]");
        }

        if (color is < 1 or > 255)
        {
            return Failure("E-LAYER-COLOR: colorIndex phải từ 1 đến 255");
        }

        var layerName = (rawLayer ?? name!).Trim();
        if (layerName.Length is 0 or > 255)
        {
            return Failure("E-LAYER-NAME: layer tối đa 255 ký tự");
        }

        try
        {
            SymbolUtilityServices.ValidateSymbolName(layerName, false);
        }
        catch (Autodesk.AutoCAD.Runtime.Exception)
        {
            return Failure("E-LAYER-NAME: tên layer chứa ký tự không hợp lệ");
        }

        var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        var layerNew = !layers.Has(layerName);
        if (!layerNew)
        {
            var existing = (LayerTableRecord)tr.GetObject(layers[layerName], OpenMode.ForRead);
            if (existing.IsLocked || existing.IsFrozen)
            {
                return Failure($"E-LAYER-LOCKED: layer \"{layerName}\" đang khoá hoặc đóng băng; mở khoá rồi thử lại");
            }
        }

        var blocks = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
        var hasDefinition = blocks.Has(name!);
        Database? source = null;
        var sourceId = ObjectId.Null;
        if (!hasDefinition)
        {
            // Định nghĩa block chỉ lấy từ KHO-BLOCK-MEP.dwg do hub chỉ định; đường dẫn lạ (khác tên file, UNC) bị từ chối.
            if (string.IsNullOrEmpty(khoPath)
                || !Path.IsPathRooted(khoPath)
                || khoPath.StartsWith(@"\\", StringComparison.Ordinal)
                || !string.Equals(Path.GetFileName(khoPath), KhoFileName, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(khoPath))
            {
                return Failure($"E-KHO: bản vẽ chưa có block \"{name}\" và hub không cung cấp được {KhoFileName}");
            }

            var (db2, id2, openError) = OpenKho(khoPath, name!);
            if (openError is not null)
            {
                return Failure(openError);
            }

            (source, sourceId) = (db2, id2);
        }

        using (source)
        {
            var digest = Pure.PlanDigest([
                $"block_insert:{name}:{Num(x)}:{Num(y)}:{Num(rotation)}:{Num(scale)}:{layerName.ToUpperInvariant()}"
                + $":{(layerNew ? "layer+" + color : "layer")}:{(hasDefinition ? "def" : "import")}",
            ]);
            if (Changed(digest, expected) is { } changed)
            {
                return changed;
            }

            var notes = new List<string>();
            if (!hasDefinition)
            {
                notes.Add($"nhập định nghĩa block từ {KhoFileName}");
            }

            if (layerNew)
            {
                notes.Add($"tạo layer \"{layerName}\" (màu {color})");
            }

            var where = $"({Num(x)}, {Num(y)}), xoay {Num(rotation)}°, tỉ lệ {Num(scale)}, layer \"{layerName}\"";
            var tail = notes.Count > 0 ? "; " + string.Join("; ", notes) : "";
            if (!commit)
            {
                return Done($"Sẽ chèn block \"{name}\" tại {where}{tail}", 1, [], digest);
            }

            if (layerNew)
            {
                layers.UpgradeOpen();
                var record = new LayerTableRecord { Name = layerName, Color = Color.FromColorIndex(ColorMethod.ByAci, (short)color) };
                layers.Add(record);
                tr.AddNewlyCreatedDBObject(record, true);
            }

            var definitionId = hasDefinition ? blocks[name!] : ObjectId.Null;
            if (!hasDefinition)
            {
                var map = new IdMapping();
                db.WblockCloneObjects(new ObjectIdCollection { sourceId }, db.BlockTableId, map, DuplicateRecordCloning.Ignore, false);
                definitionId = map[sourceId].Value;
            }

            var modelSpace = (BlockTableRecord)tr.GetObject(blocks[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
            var reference = new BlockReference(new Point3d(x, y, 0), definitionId)
            {
                Layer = layerName,
                Rotation = rotation * Math.PI / 180.0,
                ScaleFactors = new Scale3d(scale),
            };
            modelSpace.AppendEntity(reference);
            tr.AddNewlyCreatedDBObject(reference, true);
            return Done($"Đã chèn block \"{name}\" tại {where}{tail}", 1, [reference.Handle.ToString()], digest);
        }
    }

    private static JsonObject LayerSet(JsonObject config, Database db, Transaction tr, bool commit, string? expected)
    {
        var error = new[]
        {
            Pure.GetString(config, "name", out var rawName),
            Pure.GetInt(config, "colorIndex", out var color),
            Pure.GetBool(config, "isOff", out var off),
            Pure.GetBool(config, "isFrozen", out var frozen),
            Pure.GetBool(config, "isLocked", out var locked),
        }.FirstOrDefault(e => e is not null);
        if (error is not null)
        {
            return Failure(error);
        }

        var name = rawName?.Trim() ?? "";
        if (name.Length is 0 or > 255)
        {
            return Failure("E-LAYER-NAME: name bắt buộc, tối đa 255 ký tự");
        }

        if (name.Contains('|'))
        {
            return Failure("E-LAYER-XREF: layer của xref không sửa qua lệnh này");
        }

        if (color is < 1 or > 255)
        {
            return Failure("E-LAYER-COLOR: colorIndex phải từ 1 đến 255");
        }

        if (off is null && frozen is null && locked is null && color is null)
        {
            return Failure("E-LAYER-NOOP: cần ít nhất một trong isOff, isFrozen, isLocked, colorIndex");
        }

        var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        if (!table.Has(name))
        {
            return Failure($"E-LAYER-MISSING: không có layer \"{name}\"");
        }

        var id = table[name];
        if (frozen == true && id == db.Clayer)
        {
            return Failure("E-LAYER-CURRENT: không đóng băng layer hiện hành");
        }

        var current = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
        var digest = Pure.PlanDigest(
        [
            $"set:{current.Name.ToUpperInvariant()}:{current.IsOff}:{current.IsFrozen}:{current.IsLocked}:{current.Color.ColorIndex}",
        ]);
        if (Changed(digest, expected) is { } changed)
        {
            return changed;
        }

        var changes = new List<string>();
        if (off is not null) { changes.Add($"isOff={off}"); }
        if (frozen is not null) { changes.Add($"isFrozen={frozen}"); }
        if (locked is not null) { changes.Add($"isLocked={locked}"); }
        if (color is not null) { changes.Add($"colorIndex={color}"); }
        var summary = $"layer \"{name}\": {string.Join(", ", changes)}";
        if (!commit)
        {
            return Done("Sẽ đổi " + summary, 1, [], digest);
        }

        var record = (LayerTableRecord)tr.GetObject(id, OpenMode.ForWrite);
        if (off is not null) { record.IsOff = off.Value; }
        if (frozen is not null) { record.IsFrozen = frozen.Value; }
        if (locked is not null) { record.IsLocked = locked.Value; }
        if (color is not null) { record.Color = Color.FromColorIndex(ColorMethod.ByAci, (short)color.Value); }
        return Done("Đã đổi " + summary, 1, [record.Handle.ToString()], digest);
    }

    private static JsonObject EntityDelete(JsonObject config, Database db, Transaction tr, bool commit, string? expected)
    {
        if (config["handles"] is not JsonArray array || array.Count is 0 or > 500)
        {
            return Failure("E-DELETE-ARGS: handles là mảng 1–500 chuỗi hex");
        }

        var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        var found = new Dictionary<long, (ObjectId Id, string Handle, string Kind, string Layer)>();
        var problems = new List<string>();
        foreach (var item in array)
        {
            var text = item is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            if (!Pure.TryParseHandle(text, out var value, out var canonical))
            {
                problems.Add($"{text}: không phải handle hex 1–16 chữ số");
                continue;
            }

            if (found.ContainsKey(value))
            {
                continue; // trùng handle (khác cách viết) gộp làm một
            }

            if (!db.TryGetObjectId(new Handle(value), out var id) || id.IsErased
                || !id.ObjectClass.IsDerivedFrom(Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Entity))))
            {
                problems.Add($"{canonical}: không có phần tử này");
                continue;
            }

            var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
            // Chỉ phần tử nằm trực tiếp trong không gian mô hình/layout. Phần tử trong định nghĩa block, ATTRIB, VERTEX… bị từ chối.
            if (entity.OwnerId.ObjectClass.DxfName != "BLOCK_RECORD"
                || !((BlockTableRecord)tr.GetObject(entity.OwnerId, OpenMode.ForRead)).IsLayout)
            {
                problems.Add($"{canonical}: không nằm trực tiếp trong không gian mô hình/layout (trong block, thuộc tính hoặc đỉnh)");
                continue;
            }

            if (((LayerTableRecord)tr.GetObject(table[entity.Layer], OpenMode.ForRead)).IsLocked)
            {
                problems.Add($"{canonical}: layer \"{entity.Layer}\" đang khoá");
                continue;
            }

            found[value] = (id, entity.Handle.ToString(), id.ObjectClass.DxfName, entity.Layer);
        }

        if (problems.Count > 0)
        {
            return Failure("E-DELETE-REJECTED: " + string.Join("; ", problems.Take(10)) + ". Chưa xoá gì");
        }

        var ordered = found.OrderBy(f => f.Key).Select(f => f.Value).ToList();
        var digest = Pure.PlanDigest(ordered.Select(f => $"del:{f.Handle}:{f.Kind}:{f.Layer}"));
        if (Changed(digest, expected) is { } changed)
        {
            return changed;
        }

        var notes = ordered.Select(f => $"{f.Handle}: {f.Kind} @ {f.Layer}").ToList();
        if (!commit)
        {
            return Done($"Sẽ xoá {ordered.Count} phần tử", ordered.Count, ordered.Select(f => f.Handle), digest, notes);
        }

        foreach (var f in ordered)
        {
            tr.GetObject(f.Id, OpenMode.ForWrite).Erase();
        }

        return Done($"Đã xoá {ordered.Count} phần tử", ordered.Count, ordered.Select(f => f.Handle), digest, notes);
    }

    private static JsonObject TextReplace(JsonObject config, Database db, Transaction tr, bool commit, string? expected)
    {
        var error = new[]
        {
            Pure.GetString(config, "find", out var findArg),
            Pure.GetString(config, "replace", out var replaceArg),
            Pure.GetInt(config, "maxChanges", out var capArg),
        }.FirstOrDefault(e => e is not null);
        if (error is not null)
        {
            return Failure(error);
        }

        var find = findArg ?? "";
        var replace = replaceArg;
        if (find.Length is 0 or > 200 || replace is null || replace.Length > 1000)
        {
            return Failure("E-TEXT-ARGS: find 1–200 ký tự, replace tối đa 1000 ký tự (có thể rỗng)");
        }

        var cap = capArg ?? DefaultChanges;
        if (cap is < 1 or > MaxChanges)
        {
            return Failure($"E-TEXT-ARGS: maxChanges phải từ 1 đến {MaxChanges}");
        }

        var replaceFormats = Pure.HasFormatChars(replace); // chèn \ { } vào MText sẽ tạo mã định dạng mới: không cho
        var locked = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
        var space = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
        var hits = new List<(ObjectId Id, string Handle, string Original)>();
        var skippedLocked = 0;
        var skippedFormat = 0;
        foreach (ObjectId id in space)
        {
            var dxf = id.ObjectClass.DxfName;
            if (dxf is not ("TEXT" or "MTEXT"))
            {
                continue;
            }

            var entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
            string current;
            if (entity is MText mt)
            {
                current = mt.Contents;
                Pure.ReplaceInMText(current, find, replace, out var parts);
                if (parts == 0)
                {
                    continue;
                }

                if (replaceFormats)
                {
                    skippedFormat++;
                    continue;
                }
            }
            else
            {
                current = ((DBText)entity).TextString;
                if (!current.Contains(find, StringComparison.Ordinal))
                {
                    continue;
                }
            }

            if (!locked.TryGetValue(entity.Layer, out var isLocked))
            {
                isLocked = ((LayerTableRecord)tr.GetObject(table[entity.Layer], OpenMode.ForRead)).IsLocked;
                locked[entity.Layer] = isLocked;
            }

            if (isLocked)
            {
                skippedLocked++;
                continue;
            }

            hits.Add((id, entity.Handle.ToString(), current));
            if (hits.Count > cap)
            {
                return Failure($"E-TEXT-TOO-MANY: nhiều hơn {cap} phần tử khớp; thu hẹp find hoặc tăng maxChanges (tối đa {MaxChanges}). Chưa đổi gì");
            }
        }

        var digest = Pure.PlanDigest(
            hits.Select(h => $"txt:{h.Handle}:{Pure.Sha256(h.Original)}").Append($"locked:{skippedLocked}").Append($"fmt:{skippedFormat}"));
        if (Changed(digest, expected) is { } changed)
        {
            return changed;
        }

        var notes = new List<string>();
        if (skippedLocked > 0) { notes.Add($"bỏ qua {skippedLocked} phần tử ở layer khoá"); }
        if (skippedFormat > 0) { notes.Add($"bỏ qua {skippedFormat} MText vì chuỗi thay thế chứa ký tự định dạng (\\ {{ }})"); }
        var note = notes.Count > 0 ? ", " + string.Join(", ", notes) : "";
        if (!commit)
        {
            return Done($"Sẽ sửa {hits.Count} phần tử{note}", hits.Count, hits.Select(h => h.Handle), digest, notes);
        }

        foreach (var (id, _, _) in hits)
        {
            var entity = (Entity)tr.GetObject(id, OpenMode.ForWrite);
            if (entity is MText mt)
            {
                mt.Contents = Pure.ReplaceInMText(mt.Contents, find, replace, out _);
            }
            else
            {
                var text = (DBText)entity;
                text.TextString = text.TextString.Replace(find, replace, StringComparison.Ordinal);
            }
        }

        return Done($"Đã sửa {hits.Count} phần tử{note}", hits.Count, hits.Select(h => h.Handle), digest, notes);
    }
}
