using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SneakyFit.Application;
using static SneakyFit.Desktop.Views.D;

namespace SneakyFit.Desktop;

public partial class MainWindow
{
    private readonly CancellationTokenSource _phoneLifetime = new();
    private readonly DispatcherTimer _phoneTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool _phoneSyncBusy;
    private string _phoneSyncStatus = "Продукты придут, даже если ПК выключен.";
    private Action? _refreshPhoneSettings;
    private DateTimeOffset _phoneRetryAfter;
    private Guid _phoneProfile;
    private IReadOnlyList<SneakyFit.Domain.MealTemplate>? _syncedPhoneMeals;

    private void StartPhoneSync()
    {
        _phoneTimer.Tick += async (_, _) => await SyncPhoneFoods();
        _phoneTimer.Start();
        Loaded += async (_, _) => await SyncPhoneFoods();
    }

    private void SetPhoneStatus(string value)
    {
        _phoneSyncStatus = value;
        _refreshPhoneSettings?.Invoke();
    }

    private async Task SyncPhoneFoods(bool explicitRequest = false)
    {
        if (_phoneSyncBusy || _phoneLifetime.IsCancellationRequested) return;
        var profileId = _session.Data.Profile.Id;
        if (_phoneProfile != profileId) { _phoneProfile = profileId; _phoneRetryAfter = default; _syncedPhoneMeals = null; }
        if (!explicitRequest && DateTimeOffset.UtcNow < _phoneRetryAfter) return;
        var client = new CatalogClient(profileId);
        if (!client.IsConnected)
        {
            if (explicitRequest) EnrollmentDrawer(() => _ = SyncPhoneFoods(true));
            return;
        }
        _phoneSyncBusy = true;
        if (explicitRequest) SetPhoneStatus("Получаю продукты…");
        try
        {
            var imported = 0;
            for (var batch = 0; batch < 10; batch++)
            {
                var inbox = await client.PhoneInbox(_phoneLifetime.Token);
                EnsureCatalogProfile(profileId); _phoneLifetime.Token.ThrowIfCancellationRequested();
                if (inbox.Items.Count == 0) break;
                imported += _session.ImportMobileFoods(inbox.Items);
                // ImportMobileFoods saves the foods and replay protection in
                // one atomic write. Only then may the server clear its queue.
                await client.AcknowledgePhoneInbox(inbox.Items.Select(item => item.Id), _phoneLifetime.Token);
                EnsureCatalogProfile(profileId);
                if (!inbox.HasMore) break;
            }
            _phoneRetryAfter = default;
            SetPhoneStatus("Синхронизировано · " + DateTime.Now.ToString("HH:mm"));
            if (imported > 0) Notify("В дневник добавлено с телефона: " + imported);
            else if (explicitRequest) Notify("Все продукты уже на ПК ✓");
            var meals = _session.Data.Profile.MealTemplates.ToArray();
            if (_syncedPhoneMeals is null || !_syncedPhoneMeals.SequenceEqual(meals))
            {
                await client.UpdatePhoneMeals(meals, _phoneLifetime.Token);
                EnsureCatalogProfile(profileId);
                _syncedPhoneMeals = meals;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (_session.Data.Profile.Id != profileId || _phoneLifetime.IsCancellationRequested) return;
            _phoneRetryAfter = DateTimeOffset.UtcNow + (error is CatalogRequestException { RetryAfter: { } delay } ? delay :
                error is CatalogRequestException { Status: 404 or 401 } ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(30));
            SetPhoneStatus(error is CatalogRequestException { Status: 401 } ? "Войдите в каталог заново" :
                error is CatalogRequestException { Status: 404 } ? "Сервер сканера ещё не обновлён" : "Ожидаю соединения");
            if (explicitRequest) Notify(error.Message);
        }
        finally { _phoneSyncBusy = false; }
    }

    private UIElement PhoneSettings()
    {
        var status = T(_phoneSyncStatus, CaptionSize, Muted);
        _refreshPhoneSettings = () => status.Text = _phoneSyncStatus;
        return S(Primary("Подключить телефон", PairPhoneDrawer),
            M(H(Btn("Устройства", PhoneDevicesDrawer), M(CatalogAction("Синхронизировать", () => SyncPhoneFoods(true)), left: 8)), top: 10),
            M(status, top: 10));
    }

    private void PairPhoneDrawer()
    {
        var profileId = _session.Data.Profile.Id;
        var client = new CatalogClient(profileId);
        if (!client.IsConnected) { EnrollmentDrawer(PairPhoneDrawer); return; }
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_phoneLifetime.Token);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        var qr = new Image { Width = 240, Height = 240, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.NearestNeighbor);
        var caption = T("Готовлю QR-код…", BodySize, Muted);
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        var status = T("", CaptionSize, Muted); status.HorizontalAlignment = HorizontalAlignment.Center;
        var body = S(M(qr, bottom: 18), caption, M(status, top: 8));
        string? pairUrl = null;
        DateTimeOffset expiresAt = default;
        HashSet<string> previousDevices = [];
        var polling = false;
        async Task Generate()
        {
            timer.Stop(); pairUrl = null; qr.Source = null; qr.Visibility = Visibility.Visible;
            caption.Text = "Готовлю QR-код…"; status.Text = "";
            previousDevices = (await client.Phones(lifetime.Token)).Devices.Select(device => device.Id).ToHashSet();
            EnsureCatalogProfile(profileId); lifetime.Token.ThrowIfCancellationRequested();
            var pairing = await client.PairPhone(_session.Data.Profile.MealTemplates, lifetime.Token);
            EnsureCatalogProfile(profileId); lifetime.Token.ThrowIfCancellationRequested();
            if (!Uri.TryCreate(pairing.PairUrl, UriKind.Absolute, out var address) ||
                address.Scheme != Uri.UriSchemeHttps || address.Host != "sneakyos.run.place" || !address.IsDefaultPort || address.UserInfo.Length != 0 || address.AbsolutePath != "/sneakyfit/")
                throw new InvalidOperationException("Не удалось получить ссылку подключения.");
            pairUrl = pairing.PairUrl;
            expiresAt = DateTimeOffset.UtcNow.AddSeconds(pairing.ExpiresInSeconds);
            qr.Source = PhoneQr(pairUrl);
            caption.Text = "Наведите камеру телефона";
            caption.Foreground = B(Muted);
            status.Text = "Одноразовый QR-код · 10 минут";
            timer.Start();
        }
        var refresh = CatalogAction("Обновить QR", Generate);
        var copy = Btn("Скопировать ссылку", () => Safe(() =>
        {
            if (pairUrl is null || DateTimeOffset.UtcNow >= expiresAt) throw new InvalidOperationException("Обновите QR-код.");
            Clipboard.SetText(pairUrl); Notify("Ссылка скопирована");
        }));
        timer.Tick += async (_, _) =>
        {
            if (polling || lifetime.IsCancellationRequested) return;
            if (DateTimeOffset.UtcNow >= expiresAt)
            {
                timer.Stop(); pairUrl = null; qr.Source = null; caption.Text = "QR-код истёк"; status.Text = "Нажмите «Обновить QR»"; return;
            }
            polling = true;
            try
            {
                var devices = await client.Phones(lifetime.Token);
                EnsureCatalogProfile(profileId); lifetime.Token.ThrowIfCancellationRequested();
                if (devices.Devices.Any(device => !previousDevices.Contains(device.Id)))
                {
                    timer.Stop(); pairUrl = null; qr.Visibility = Visibility.Collapsed;
                    caption.Text = "Телефон подключён ✓"; caption.Foreground = B(Mint);
                    status.Text = "Можно сканировать";
                    await SyncPhoneFoods();
                }
            }
            catch (OperationCanceledException) { timer.Stop(); }
            catch (Exception) { status.Text = "Ожидаю соединения"; }
            finally { polling = false; }
        };
        Drawer("Подключить телефон", body, H(M(copy, right: 8), refresh), width: 440);
        _releaseDrawer = () => { timer.Stop(); lifetime.Cancel(); };
        _ = Initial();
        async Task Initial()
        {
            refresh.IsEnabled = false;
            try { await Generate(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!lifetime.IsCancellationRequested) { caption.Text = error.Message; status.Text = ""; } }
            finally { refresh.IsEnabled = true; }
        }
    }

    private void PhoneDevicesDrawer()
    {
        var profileId = _session.Data.Profile.Id;
        var client = new CatalogClient(profileId);
        if (!client.IsConnected) { EnrollmentDrawer(PhoneDevicesDrawer); return; }
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_phoneLifetime.Token);
        var body = S(T("Загружаю…", BodySize, Muted));
        async Task Refresh()
        {
            var response = await client.Phones(lifetime.Token);
            EnsureCatalogProfile(profileId); lifetime.Token.ThrowIfCancellationRequested();
            body.Children.Clear();
            if (response.Devices.Count == 0) body.Children.Add(T("Телефон ещё не подключён", BodySize, Muted));
            foreach (var device in response.Devices)
            {
                var caption = device.LastSeenAt is { } seen ? "Последний вход · " + seen.ToLocalTime().ToString("dd.MM HH:mm") : "Подключено · " + device.CreatedAt.ToLocalTime().ToString("dd.MM HH:mm");
                body.Children.Add(M(Between(S(T(device.Name, BodySize, Ink, true), M(T(caption, CaptionSize, Muted), top: 4)),
                    M(CatalogAction("Отключить", async () =>
                    {
                        EnsureCatalogProfile(profileId);
                        await client.RevokePhone(device.Id, lifetime.Token);
                        await Refresh();
                    }), left: 16)), bottom: 14));
            }
        }
        Drawer("Мои устройства", body, Primary("Подключить телефон", PairPhoneDrawer));
        _releaseDrawer = lifetime.Cancel;
        _ = Initial();
        async Task Initial()
        {
            try { await Refresh(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!lifetime.IsCancellationRequested) { body.Children.Clear(); body.Children.Add(T(error.Message, BodySize, Coral)); } }
        }
    }

    private static BitmapSource PhoneQr(string text)
    {
        var matrix = new ZXing.QrCode.QRCodeWriter().encode(text, ZXing.BarcodeFormat.QR_CODE, 240, 240,
            new Dictionary<ZXing.EncodeHintType, object> { [ZXing.EncodeHintType.MARGIN] = 4 });
        var pixels = new byte[matrix.Width * matrix.Height * 4];
        for (var y = 0; y < matrix.Height; y++)
            for (var x = 0; x < matrix.Width; x++)
            {
                var offset = (y * matrix.Width + x) * 4;
                var color = matrix[x, y] ? (byte)0 : (byte)255;
                pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = color; pixels[offset + 3] = 255;
            }
        var bitmap = BitmapSource.Create(matrix.Width, matrix.Height, 96, 96, PixelFormats.Bgra32, null, pixels, matrix.Width * 4);
        bitmap.Freeze(); return bitmap;
    }
}
