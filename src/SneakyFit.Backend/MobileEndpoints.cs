namespace SneakyFit.Backend;

public static class MobileEndpoints
{
    private const string Cookie = "SneakyFit.Scanner";
    public static void MapMobileEndpoints(this WebApplication app)
    {
        var origin = (app.Configuration["SneakyFit:PublicOrigin"] ?? "https://sneakyos.run.place").TrimEnd('/');
        static Identity Desktop(HttpContext c) => (Identity)c.Items["identity"]!;
        static MobileSession Phone(HttpContext c, Store db) => db.AuthenticateMobile(c.Request.Cookies[Cookie])
            ?? throw new ApiException(401, "Подключите телефон в SneakyFit на ПК.");
        void WriteAllowed(HttpContext c)
        {
            if (c.Request.Headers["X-SneakyFit-Client"] != "scanner" || c.Request.Headers.Origin != origin)
                throw new ApiException(403, "Откройте сканер заново.");
        }
        static object SessionInfo(MobileSession session, Store db) => new { connected = true, deviceId = session.DeviceId, deviceName = session.DeviceName, meals = db.MobileMeals(session.DesktopId) };
        app.MapPost("/api/mobile/pair", (HttpContext c, Store db, MobileSettings settings) => db.CreateMobilePair(Desktop(c), settings, origin));
        app.MapPut("/api/mobile/settings", (HttpContext c, Store db, MobileSettings settings) => { db.SaveMobileSettings(Desktop(c).DeviceId, settings); return new { ok = true }; });
        app.MapGet("/api/mobile/devices", (HttpContext c, Store db) => new { devices = db.MobileDevices(Desktop(c).DeviceId) });
        app.MapDelete("/api/mobile/devices/{id}", (string id, HttpContext c, Store db) => new { revoked = db.RevokeMobile(Desktop(c).DeviceId, id) });
        app.MapGet("/api/mobile/inbox", (HttpContext c, Store db) => db.MobileInbox(Desktop(c).DeviceId));
        app.MapPost("/api/mobile/inbox/ack", (MobileAckRequest request, HttpContext c, Store db) => { db.AckMobile(Desktop(c).DeviceId, request.Ids); return new { ok = true }; });

        app.MapGet("/sneakyfit/api/session", (HttpContext c, Store db) => SessionInfo(Phone(c, db), db));
        app.MapPost("/sneakyfit/api/session", (EnrollmentRequest request, HttpContext c, Store db) =>
        {
            WriteAllowed(c);
            var result = db.EnrollMobile(request);
            c.Response.Cookies.Append(Cookie, result.Token, new CookieOptions { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/sneakyfit", MaxAge = TimeSpan.FromDays(365), IsEssential = true });
            return SessionInfo(result.Session, db);
        }).RequireRateLimiting("enrollment");
        app.MapDelete("/sneakyfit/api/session", (HttpContext c, Store db) =>
        {
            WriteAllowed(c); var session = db.AuthenticateMobile(c.Request.Cookies[Cookie]);
            if (session is not null) db.RevokeMobile(session.DesktopId, session.DeviceId);
            c.Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/sneakyfit", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Lax });
            return new { connected = false };
        });
        app.MapGet("/sneakyfit/api/barcode/{code}", async (string code, HttpContext c, Store db, IExternalCatalog off, CancellationToken cancellation) =>
        {
            var session = Phone(c, db); var barcode = FoodValidation.CanonicalBarcode(code);
            return db.MobileProduct(session.UserId, barcode) ?? await off.Barcode(barcode, cancellation) ?? throw new ApiException(404, "Нет в базе");
        }).RequireRateLimiting("catalog");
        app.MapPost("/sneakyfit/api/inbox", async (MobileAddRequest request, HttpContext c, Store db, IExternalCatalog off, CancellationToken cancellation) =>
        {
            WriteAllowed(c); var session = Phone(c, db); request = Store.ValidateMobileAdd(request);
            var item = db.ExistingMobileItem(session.UserId, request);
            if (item is null)
            {
                // Barcode() reuses the result of the camera lookup, including a confirmed miss.
                // A label correction on an existing OFF item must keep its original catalog ID.
                var canonical = db.MobileProduct(session.UserId, request.Barcode) ?? await off.Barcode(request.Barcode, cancellation);
                item = db.QueueMobile(session, request, canonical);
            }
            return new { item.Id, item.Product, queued = true, item.Date, item.Meal, item.Grams, item.Kind };
        }).RequireRateLimiting("catalog");
    }
}
