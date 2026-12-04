using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SneakyFit.Application;
using static SneakyFit.Desktop.Views.D;

namespace SneakyFit.Desktop;

public partial class MainWindow
{
    private UIElement SettingsPage()
    {
        Expander Section(string title, string glyph, string background, string foreground, Func<string> summary, UIElement body)
        {
            var detail = T("", CaptionSize, "#655F72");
            detail.TextWrapping = TextWrapping.NoWrap;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
            var symbol = Icon(glyph, 18, foreground);
            symbol.HorizontalAlignment = HorizontalAlignment.Center;
            var badge = Surface(symbol, background, 0, 12);
            badge.Width = badge.Height = 36;
            badge.VerticalAlignment = VerticalAlignment.Center;
            var header = new DockPanel();
            header.Children.Add(M(badge, right: 12));
            header.Children.Add(S(T(title, SubheadingSize, Ink, true), M(detail, top: 2)));
            var section = new Expander
            {
                Header = header, Content = body, IsExpanded = _expandedSettings.Contains(title),
                Margin = new Thickness(0, 0, 0, 8)
            };
            section.Expanded += (_, _) => _expandedSettings.Add(title);
            section.Collapsed += (_, _) => _expandedSettings.Remove(title);
            AutomationProperties.SetName(section, title);
            void Refresh()
            {
                detail.Text = summary();
                AutomationProperties.SetHelpText(section, detail.Text);
            }
            _refreshProfile += Refresh;
            Refresh();
            return section;
        }

        var meals = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = MealSettings() };
        var templates = _session.Data.Profile.MealTemplates;
        _refreshProfile += () =>
        {
            var current = _session.Data.Profile.MealTemplates;
            if (ReferenceEquals(current, templates)) return;
            templates = current;
            meals.Content = MealSettings();
        };
        string PersonalSummary()
        {
            var profile = _session.Data.Profile;
            var weight = _session.Data.Weight.MaxBy(entry => entry.RecordedAt)?.Kilograms;
            var fields = new List<string>();
            if (!string.IsNullOrWhiteSpace(profile.Name)) fields.Add(profile.Name);
            if (weight.HasValue) fields.Add(N(weight.Value, "0.##") + " кг");
            if (profile.HeightCm > 0) fields.Add(N(profile.HeightCm, "0.#") + " см");
            return fields.Count > 0 ? string.Join(" · ", fields) : "Имя, рост и вес";
        }
        string ReminderSummary()
        {
            var rules = FitAdvisor.Rules;
            var disabled = _session.Data.Profile.Advisor?.DisabledRules;
            var enabled = rules.Count(rule => disabled?.Contains(rule.Key) != true);
            return enabled == 0 ? "Напоминания выключены" : $"Напоминания · {enabled} из {rules.Count}";
        }

        _personalSection = Section(PersonalSection, "\uE77B", "#ECE5FB", "#7752AD", PersonalSummary, PersonalSettings());
        var nutrition = NutritionSettings(out var norm);
        var diary = S(M(T("Мой дневник", HeadingSize, Ink, true), bottom: 12),
            _personalSection,
            Section("Питание и цель", "\uE82D", "#E1F1E9", "#32745C", () => norm.Text + " сегодня", nutrition),
            Section("Приёмы пищи", "\uE823", "#FFF0D7", "#886420", () => string.Join(" · ", _session.Data.Profile.MealTemplates.Select(m => m.Name)), meals),
            Section("Фиткот", "\uEA8F", "#F8E8F0", "#995776", ReminderSummary, AdvisorSettings()));
        var app = S(M(T("Приложение", HeadingSize, Ink, true), bottom: 12),
            Section("Телефон", "\uE8EA", "#E5ECFB", "#4A6AA4", () => "Сканер и синхронизация", PhoneSettings()),
            Section("Каталог продуктов", "\uE8F1", "#E1F1E9", "#32745C", () => "Мои продукты и приглашения", CatalogSettings()),
            Section("Файл профиля", "\uE8B7", "#FFF0D7", "#886420", () => "Сохранить или восстановить", DataSettings()),
            Section("Обновления", "\uE895", "#ECE5FB", "#7752AD", () => "Версия " + VersionLabel(InstalledVersion), UpdateSettings()));
        var page = Pair(diary, app, gap: 24);
        page.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/SneakyFit;component/Views/SettingsSection.xaml", UriKind.Relative)
        });
        return page;
    }
}
