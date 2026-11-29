using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Integrations.EntertainingIsland.Actions;
using ClassIsland.Integrations.EntertainingIsland.Models;
using ClassIsland.Integrations.EntertainingIsland.Services;
using ClassIsland.Shared;

namespace ClassIsland.Integrations.EntertainingIsland.Views.SettingsPages;

[SettingsPageInfo("entertainingisland.settings", "RSS 新闻与体育赛事", "\uEEAD", "\uEEAD")]
[Group("classbar.integrations")]
public partial class EntertainingIslandSettingsPage : SettingsPageBase
{
    private readonly EntertainingIslandSettingsStore _store;
    private bool _isSyncingLeagueCombo;

    /// <summary>RSS 预设源（供 XAML 绑定）。</summary>
    public IReadOnlyList<PresetEntry> PresetSources { get; } =
        RssPresets.Feeds.Select(f => new PresetEntry(f.Name, f.Url)).ToList();

    public EntertainingIslandSettingsPage()
    {
        InitializeComponent();
        _store = IAppHost.GetService<EntertainingIslandSettingsStore>();
        DataContext = _store;
        LoadLeaguePresets();
    }

    private void LoadLeaguePresets()
    {
        _isSyncingLeagueCombo = true;
        LeagueCombo.Items.Clear();
        foreach (var preset in SportsSettings.LeaguePresets.Where(p => p.Id != "__custom__"))
        {
            LeagueCombo.Items.Add(new LeagueComboItem(preset.Name, preset.Id));
        }

        var selected = LeagueCombo.Items.OfType<LeagueComboItem>()
            .FirstOrDefault(i => i.Id == _store.Sports.SelectedLeagueId) ??
            LeagueCombo.Items.OfType<LeagueComboItem>().First();
        LeagueCombo.SelectedItem = selected;
        _isSyncingLeagueCombo = false;
    }

    private void LeagueCombo_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingLeagueCombo || LeagueCombo.SelectedItem is not LeagueComboItem item)
        {
            return;
        }

        _store.Sports.SelectedLeagueId = item.Id;
    }

    private void OnPresetClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string url })
        {
            _store.Rss.RssFeedUrl = url;
        }
    }

    private async void TestRssButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button)
        {
            button.IsEnabled = false;
        }

        try
        {
            await RssNotificationAction.ShowRssNotificationCore();
        }
        finally
        {
            if (sender is Button button2)
            {
                button2.IsEnabled = true;
            }
        }
    }

    private async void TestSportsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button)
        {
            button.IsEnabled = false;
        }

        try
        {
            await SportsNotificationAction.ShowSportsNotificationCore();
        }
        finally
        {
            if (sender is Button button2)
            {
                button2.IsEnabled = true;
            }
        }
    }

    private async void TestFullscreenNewsButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button)
        {
            button.IsEnabled = false;
        }

        try
        {
            await FullscreenNewsAction.ShowFullscreenNewsCore();
        }
        finally
        {
            if (sender is Button button2)
            {
                button2.IsEnabled = true;
            }
        }
    }

    private async void TestIntroButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button)
        {
            button.IsEnabled = false;
        }

        try
        {
            await FullscreenNewsWindow.PreviewIntroAsync();
        }
        finally
        {
            if (sender is Button button2)
            {
                button2.IsEnabled = true;
            }
        }
    }

    private record LeagueComboItem(string Name, string Id)
    {
        public override string ToString() => Name;
    }

    public record PresetEntry(string Name, string Url);
}
