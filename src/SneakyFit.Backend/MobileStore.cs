using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace SneakyFit.Backend;

public sealed record MobileMeal(string Name, string Time);
public sealed record MobileSettings(MobileMeal[]? Meals);
public sealed record MobileAddRequest(string Barcode, string OperationId, string Date, string Meal, decimal Grams, CustomFoodRequest? Custom = null, string Kind = "eaten", string? MealTime = null);
public sealed record MobileInboxItem(string Id, CatalogProduct Product, string Date, string Meal, decimal Grams, string Kind, string? MealTime);
public sealed record MobileAckRequest(string[] Ids);
public sealed record MobileSession(string UserId, string DeviceId, string DeviceName, string DesktopId);

public sealed partial class Store
{
    private static readonly MobileMeal[] DefaultMeals = [new("Завтрак", "08:30"), new("Обед", "13:00"), new("Перекус", "16:00"), new("Ужин", "19:30")];
    private static void InitializeMobile(SqliteConnection db)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS mobile_pairs(hash TEXT PRIMARY KEY, user_id TEXT NOT NULL REFERENCES users(id), parent_device TEXT NOT NULL REFERENCES devices(id), expires_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS mobile_devices(device_id TEXT PRIMARY KEY REFERENCES devices(id), desktop_id TEXT NOT NULL REFERENCES devices(id), expires_at INTEGER NOT NULL, last_seen_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS mobile_settings(desktop_id TEXT PRIMARY KEY REFERENCES devices(id), body TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS mobile_inbox(id TEXT PRIMARY KEY, user_id TEXT NOT NULL REFERENCES users(id), device_id TEXT NOT NULL REFERENCES devices(id), operation_id TEXT NOT NULL, request_hash TEXT NOT NULL, body TEXT NOT NULL, created_at INTEGER NOT NULL, acknowledged_at INTEGER, UNIQUE(user_id,operation_id));
            CREATE INDEX IF NOT EXISTS mobile_inbox_pending ON mobile_inbox(user_id,acknowledged_at,created_at);
            """;
        command.ExecuteNonQuery();
    }

    public object CreateMobilePair(Identity identity, MobileSettings settings, string origin)
    {
        var meals = ValidateMeals(settings.Meals);
        using var db = Open(); using var tx = db.BeginTransaction();
        RecordInviteRequest(db, tx, identity.UserId);
        using var cleanup = Command(db, "DELETE FROM mobile_pairs WHERE expires_at<=$now OR parent_device=$device", tx, ("$now", Now), ("$device", identity.DeviceId)); cleanup.ExecuteNonQuery();
        var invite = Secret();
        using var insert = Command(db, "INSERT INTO mobile_pairs(hash,user_id,parent_device,expires_at) VALUES($hash,$user,$device,$expires)", tx,
            ("$hash", Hash(invite)), ("$user", identity.UserId), ("$device", identity.DeviceId), ("$expires", Now + 600)); insert.ExecuteNonQuery();
        WriteMobileSettings(db, tx, identity.DeviceId, meals); tx.Commit();
        return new { invite, expiresInSeconds = 600, pairUrl = origin + "/sneakyfit/#pair=" + invite };
    }

    private static MobileMeal[] ValidateMeals(MobileMeal[]? meals)
    {
        if (meals is null || meals.Length == 0) return DefaultMeals;
        if (meals.Length > 20) throw new ApiException(400, "Слишком много приёмов пищи.");
        return meals.Select(m => new MobileMeal(FoodValidation.Text(m.Name, "Приём пищи", 80, true),
            TimeOnly.TryParseExact(m.Time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time.ToString("HH:mm", CultureInfo.InvariantCulture)
                : throw new ApiException(400, "Проверьте время приёма пищи."))).DistinctBy(m => m.Name).ToArray();
    }
    private static void WriteMobileSettings(SqliteConnection db, SqliteTransaction tx, string desktopId, MobileMeal[] meals)
    {
        using var command = Command(db, "INSERT INTO mobile_settings(desktop_id,body) VALUES($desktop,$body) ON CONFLICT(desktop_id) DO UPDATE SET body=excluded.body", tx,
            ("$desktop", desktopId), ("$body", JsonSerializer.Serialize(meals, JsonDefaults.Options))); command.ExecuteNonQuery();
    }
    public void SaveMobileSettings(string desktopId, MobileSettings settings)
    {
        var meals = ValidateMeals(settings.Meals); using var db = Open(); using var tx = db.BeginTransaction();
        WriteMobileSettings(db, tx, desktopId, meals); tx.Commit();
    }
    public MobileMeal[] MobileMeals(string desktopId)
    {
        using var db = Open(); using var command = Command(db, "SELECT body FROM mobile_settings WHERE desktop_id=$desktop", null, ("$desktop", desktopId));
        return command.ExecuteScalar() is string body ? JsonSerializer.Deserialize<MobileMeal[]>(body, JsonDefaults.Options)! : DefaultMeals;
    }
    public (string Token, MobileSession Session) EnrollMobile(EnrollmentRequest request)
    {
        var name = FoodValidation.Text(request.DeviceName, "Устройство", 80, true);
        if (request.Invite is not { Length: 43 }) throw new ApiException(401, "QR-код устарел. Создайте новый на ПК.");
        using var db = Open(); using var tx = db.BeginTransaction();
        using var pair = Command(db, "SELECT p.user_id,p.parent_device FROM mobile_pairs p JOIN devices d ON d.id=p.parent_device WHERE p.hash=$hash AND p.expires_at>$now AND d.revoked_at IS NULL", tx,
            ("$hash", Hash(request.Invite)), ("$now", Now));
        string user, desktopId;
        using (var reader = pair.ExecuteReader())
        {
            if (!reader.Read()) throw new ApiException(401, "QR-код устарел. Создайте новый на ПК.");
            user = reader.GetString(0); desktopId = reader.GetString(1);
        }
        using var consume = Command(db, "DELETE FROM mobile_pairs WHERE hash=$hash", tx, ("$hash", Hash(request.Invite))); consume.ExecuteNonQuery();
        var token = Secret(); var id = Guid.NewGuid().ToString("N");
        using var device = Command(db, "INSERT INTO devices(id,user_id,name,token_hash,created_at) VALUES($id,$user,$name,$hash,$now)", tx,
            ("$id", id), ("$user", user), ("$name", name), ("$hash", Hash(token)), ("$now", Now)); device.ExecuteNonQuery();
        using var mobile = Command(db, "INSERT INTO mobile_devices(device_id,desktop_id,expires_at,last_seen_at) VALUES($id,$desktop,$expires,$now)", tx,
            ("$desktop", desktopId), ("$id", id), ("$expires", Now + 365L * 86400), ("$now", Now)); mobile.ExecuteNonQuery();
        tx.Commit(); return (token, new(user, id, name, desktopId));
    }
    public MobileSession? AuthenticateMobile(string? token)
    {
        if (token is not { Length: 43 } || token.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return null;
        using var db = Open();
        using var command = Command(db, "SELECT d.user_id,d.id,d.name,m.desktop_id FROM devices d JOIN mobile_devices m ON m.device_id=d.id WHERE d.token_hash=$hash AND d.revoked_at IS NULL AND m.expires_at>$now", null,
            ("$hash", Hash(token)), ("$now", Now));
        MobileSession? session;
        using (var reader = command.ExecuteReader()) session = reader.Read() ? new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)) : null;
        if (session is not null)
        {
            using var seen = Command(db, "UPDATE mobile_devices SET last_seen_at=$now WHERE device_id=$id AND last_seen_at<$cutoff", null,
                ("$now", Now), ("$id", session.DeviceId), ("$cutoff", Now - 60)); seen.ExecuteNonQuery();
        }
        return session;
    }
    public object[] MobileDevices(string desktopId)
    {
        using var db = Open(); using var command = Command(db, "SELECT d.id,d.name,d.created_at,m.last_seen_at FROM devices d JOIN mobile_devices m ON m.device_id=d.id WHERE m.desktop_id=$desktop AND d.revoked_at IS NULL AND m.expires_at>$now ORDER BY d.created_at", null, ("$desktop", desktopId), ("$now", Now));
        using var reader = command.ExecuteReader(); var items = new List<object>();
        while (reader.Read()) items.Add(new { id = reader.GetString(0), name = reader.GetString(1), createdAt = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(2)), lastSeenAt = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(3)) });
        return items.ToArray();
    }
    public bool RevokeMobile(string desktopId, string id)
    {
        using var db = Open(); using var command = Command(db, "UPDATE devices SET revoked_at=$now WHERE id=$id AND revoked_at IS NULL AND EXISTS (SELECT 1 FROM mobile_devices WHERE device_id=devices.id AND desktop_id=$desktop)", null,
            ("$now", Now), ("$id", id), ("$desktop", desktopId)); return command.ExecuteNonQuery() == 1;
    }
    public static MobileAddRequest ValidateMobileAdd(MobileAddRequest request)
    {
        if (!Guid.TryParseExact(request.OperationId, "D", out _) && !Guid.TryParseExact(request.OperationId, "N", out _)) throw new ApiException(400, "Некорректная операция.");
        if (!DateOnly.TryParseExact(request.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            || date.Year < 2000 || date.Year > 2100) throw new ApiException(400, "Проверьте дату.");
        if (request.Grams is <= 0 or > 10000) throw new ApiException(400, "Количество: от 0 до 10 000 г / мл.");
        if (request.Kind is not ("eaten" or "planned") || request.MealTime is not null && !TimeOnly.TryParseExact(request.MealTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ApiException(400, "Проверьте приём пищи.");
        return request with { Barcode = FoodValidation.CanonicalBarcode(request.Barcode ?? ""), Meal = FoodValidation.Text(request.Meal, "Приём пищи", 80, true) };
    }
    private static string MobileRequestHash(MobileAddRequest request) => Hash(JsonSerializer.Serialize(request, JsonDefaults.Options));
    private static MobileInboxItem? ExistingMobileItem(SqliteConnection db, SqliteTransaction? tx, string userId, MobileAddRequest request)
    {
        using var command = Command(db, "SELECT request_hash,body FROM mobile_inbox WHERE user_id=$user AND operation_id=$operation", tx, ("$user", userId), ("$operation", request.OperationId));
        using var reader = command.ExecuteReader(); if (!reader.Read()) return null;
        if (reader.GetString(0) != MobileRequestHash(request)) throw new ApiException(409, "Эта операция уже сохранена с другими данными.");
        return JsonSerializer.Deserialize<MobileInboxItem>(reader.GetString(1), JsonDefaults.Options)!;
    }
    public MobileInboxItem? ExistingMobileItem(string userId, MobileAddRequest request)
    {
        using var db = Open(); return ExistingMobileItem(db, null, userId, request);
    }
    public CatalogProduct? MobileProduct(string userId, string barcode)
    {
        using var db = Open();
        using var lookup = Command(db, "SELECT body FROM user_foods WHERE user_id=$user AND json_extract(body,'$.barcode')=$code ORDER BY updated_at DESC LIMIT 1", null,
            ("$user", userId), ("$code", barcode));
        return lookup.ExecuteScalar() is string body
            ? JsonSerializer.Deserialize<CatalogProduct>(body, JsonDefaults.Options) : CustomByBarcode(barcode);
    }
    public MobileInboxItem QueueMobile(MobileSession session, MobileAddRequest request, CatalogProduct? external)
    {
        var requested = request.Custom is null ? null : FoodValidation.Custom(request.Custom with { Barcode = request.Barcode });
        using var db = Open(); using var tx = db.BeginTransaction();
        if (ExistingMobileItem(db, tx, session.UserId, request) is { } replay) return replay;
        using var count = Command(db, "SELECT COUNT(*) FROM mobile_inbox WHERE user_id=$user AND acknowledged_at IS NULL", tx, ("$user", session.UserId));
        if (Convert.ToInt64(count.ExecuteScalar()) >= 2000) throw new ApiException(429, "Откройте SneakyFit на ПК, чтобы получить накопленные продукты.");
        using var find = Command(db, "SELECT body FROM custom_products WHERE identity_key=$key", tx, ("$key", "barcode:" + request.Barcode));
        var found = find.ExecuteScalar() as string;
        var canonical = external ?? (found is not null ? JsonSerializer.Deserialize<CatalogProduct>(found, JsonDefaults.Options)! : null);
        if (canonical is null && requested is null) throw new ApiException(404, "Нет в базе");
        if (canonical is null)
        {
            canonical = requested! with { Id = "custom:" + Guid.NewGuid().ToString("N"), Revision = Guid.NewGuid().ToString("N") };
            using var create = Command(db, "INSERT INTO custom_products(id,identity_key,search_text,body,created_by,created_at) VALUES($id,$key,$search,$body,$user,$now)", tx,
                ("$id", canonical.Id), ("$key", FoodValidation.IdentityKey(canonical)), ("$search", SearchText(canonical)), ("$body", JsonSerializer.Serialize(canonical, JsonDefaults.Options)), ("$user", session.UserId), ("$now", Now)); create.ExecuteNonQuery();
        }
        using var personalQuery = Command(db, "SELECT body FROM user_foods WHERE user_id=$user AND product_id=$id", tx, ("$user", session.UserId), ("$id", canonical.Id));
        var personalBody = personalQuery.ExecuteScalar() as string;
        var product = requested is null ? (personalBody is null ? canonical : JsonSerializer.Deserialize<CatalogProduct>(personalBody, JsonDefaults.Options)!)
            : requested with { Id = canonical.Id, Barcode = canonical.Barcode ?? request.Barcode, Source = canonical.Source, SourceUrl = canonical.SourceUrl,
                Details = canonical.Basis == requested.Basis ? canonical.Details : null, GramsPerMillilitre = canonical.GramsPerMillilitre };
        product = FoodValidation.Product(product, requireNutrition: true);
        if (product.Basis is not ("100g" or "100ml")) throw new ApiException(400, "Укажите КБЖУ на 100 г или 100 мл.");
        if (requested is not null || personalBody is null) product = SavePersonal(db, tx, session.UserId, product);
        var item = new MobileInboxItem(Guid.NewGuid().ToString("N"), product, request.Date, request.Meal, request.Grams, request.Kind, request.MealTime);
        using var insert = Command(db, "INSERT INTO mobile_inbox(id,user_id,device_id,operation_id,request_hash,body,created_at) VALUES($id,$user,$device,$operation,$hash,$body,$now)", tx,
            ("$id", item.Id), ("$user", session.UserId), ("$device", session.DeviceId), ("$operation", request.OperationId), ("$hash", MobileRequestHash(request)), ("$body", JsonSerializer.Serialize(item, JsonDefaults.Options)), ("$now", Now)); insert.ExecuteNonQuery();
        tx.Commit(); return item;
    }
    public object MobileInbox(string desktopId)
    {
        using var db = Open(); using var command = Command(db, "SELECT body FROM mobile_inbox WHERE device_id IN (SELECT device_id FROM mobile_devices WHERE desktop_id=$desktop) AND acknowledged_at IS NULL ORDER BY created_at,rowid LIMIT 101", null, ("$desktop", desktopId));
        using var reader = command.ExecuteReader(); var items = new List<MobileInboxItem>();
        // The desktop transport caps each response at 2 MiB. Keep a margin for the JSON envelope.
        var bytes = 0;
        while (reader.Read())
        {
            var body = reader.GetString(0);
            bytes += System.Text.Encoding.UTF8.GetByteCount(body);
            if (items.Count >= 100 || items.Count > 0 && bytes > 1500000) return new { items, hasMore = true };
            items.Add(JsonSerializer.Deserialize<MobileInboxItem>(body, JsonDefaults.Options)!);
        }
        return new { items, hasMore = false };
    }
    public void AckMobile(string desktopId, string[] ids)
    {
        if (ids is null || ids.Length > 100 || ids.Any(id => !Guid.TryParseExact(id, "N", out _))) throw new ApiException(400, "Некорректный список продуктов.");
        using var db = Open(); using var tx = db.BeginTransaction();
        foreach (var id in ids)
        {
            using var command = Command(db, "UPDATE mobile_inbox SET acknowledged_at=$now WHERE device_id IN (SELECT device_id FROM mobile_devices WHERE desktop_id=$desktop) AND id=$id AND acknowledged_at IS NULL", tx,
                ("$now", Now), ("$desktop", desktopId), ("$id", id)); command.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
