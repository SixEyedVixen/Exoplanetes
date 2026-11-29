using System.Diagnostics;
using System.Globalization;
using System.Text;
using Exoplanetes.Helpers;
using Exoplanetes.Models;
using Exoplanetes.Services;
using Microsoft.CommandPalette.Extensions;
using Microsoft.CommandPalette.Extensions.Toolkit;
using Windows.System;

namespace Exoplanetes.Pages;

/// <summary>
/// Lazily previews local covers, heroes, logos, screenshots, and (when toggled ON) cached IGDB artwork
/// for a single game, letting the user assign any image as the Hero Banner or Game Icon.
/// </summary>
internal sealed partial class ArtworkGalleryPage : DynamicListPage
{
    private readonly GameEntry _game;
    private readonly SettingsManager _settings;
    private readonly Action _onChanged;
    private string _currentSearch = string.Empty;

    public ArtworkGalleryPage(GameEntry game, SettingsManager settings, Action onChanged)
    {
        _game = game;
        _settings = settings;
        _onChanged = onChanged;

        Icon = new IconInfo("\uEB9F");
        Title = string.Format(CultureInfo.InvariantCulture, "Artwork Gallery: {0}", game.Title);
        Name = "Artwork Gallery & IGDB...";
        PlaceholderText = "Filter local & IGDB artwork (cover, hero, logo, screenshot, igdb)...";
        ShowDetails = true;

        EmptyContent = new CommandItem(new BrowseCustomHeroCommand(game, game.Title, RefreshGallery, onChanged))
        {
            Title = "No local artwork found yet",
            Subtitle = "Browse for a local cover/hero image or enable IGDB Artwork in Integrations Settings.",
            Icon = new IconInfo("\uEB9F"),
        };
    }

    public override void UpdateSearchText(string oldSearch, string newSearch)
    {
        _currentSearch = newSearch ?? string.Empty;
        RaiseItemsChanged();
    }

    public override IListItem[] GetItems()
    {
        var effectiveGame = BuildEffectiveGame();
        var assets = ArtworkService.DiscoverGameArtwork(effectiveGame, _settings.EnableIgdbArtwork);
        var query = _currentSearch.Trim();

        var items = new List<IListItem>(assets.Count + 5);

        foreach (var asset in assets)
        {
            if (!string.IsNullOrEmpty(query) && !MatchesQuery(asset, query))
            {
                continue;
            }

            var previewIcon = new IconInfo(asset.FilePath);
            var isCurrentHero = string.Equals(effectiveGame.HeroPath, asset.FilePath, StringComparison.OrdinalIgnoreCase);
            var isCurrentIcon = string.Equals(effectiveGame.IconPath, asset.FilePath, StringComparison.OrdinalIgnoreCase);

            var tags = new List<Tag>(3) { new(asset.Kind) };
            if (isCurrentHero)
            {
                tags.Add(new Tag("Active Hero"));
            }
            if (isCurrentIcon)
            {
                tags.Add(new Tag("Active Icon"));
            }

            var body = new StringBuilder();
            body.Append("**Source:** ").AppendLine(asset.Kind);
            body.AppendLine();
            body.Append("**File:** `").Append(asset.FilePath).AppendLine("`");
            body.AppendLine();
            body.AppendLine("Press **Enter** to set as Hero Banner, or open Actions to set as Game Icon or open the image file.");

            items.Add(new ListItem(new SetHeroArtworkCommand(effectiveGame, asset.FilePath, RefreshGallery, _onChanged))
            {
                Title = asset.Label,
                Subtitle = Path.GetFileName(asset.FilePath),
                Icon = previewIcon,
                Section = asset.Kind,
                Tags = [.. tags],
                Details = new Details
                {
                    Title = asset.Label,
                    HeroImage = previewIcon,
                    Body = body.ToString(),
                },
                MoreCommands = [
                    new CommandContextItem(new SetHeroArtworkCommand(effectiveGame, asset.FilePath, RefreshGallery, _onChanged)),
                    new CommandContextItem(new SetIconArtworkCommand(effectiveGame, asset.FilePath, RefreshGallery, _onChanged)),
                    new CommandContextItem(new OpenArtworkFileCommand(asset.FilePath)),
                    new CommandContextItem(new OpenArtCacheFolderCommand()),
                ],
            });
        }

        if (string.IsNullOrEmpty(query))
        {
            if (_settings.EnableIgdbArtwork)
            {
                items.Add(new ListItem(new FetchSingleIgdbArtworkCommand(effectiveGame, _settings, RefreshGallery, _onChanged))
                {
                    Title = "Fetch Artwork from IGDB",
                    Subtitle = "Download box cover, hero banner, artworks & screenshots into local disk cache",
                    Icon = new IconInfo("\uE896"),
                    Section = "Actions",
                    Tags = [new Tag("IGDB")],
                });
            }
            else
            {
                items.Add(new ListItem(new ConfigureIntegrationsPage(_settings, RefreshGallery, null))
                {
                    Title = "Enable IGDB Artwork Enrichment...",
                    Subtitle = "IGDB artwork downloading is currently OFF. Toggle it on and add your Twitch Client ID & Secret to fetch extra art.",
                    Icon = new IconInfo("\uE713"),
                    Section = "Actions",
                    Tags = [new Tag("IGDB Off")],
                });
            }

            items.Add(new ListItem(new BrowseCustomHeroCommand(effectiveGame, _game.Title, RefreshGallery, _onChanged))
            {
                Title = "Browse Local Hero / Banner Image...",
                Subtitle = "Pick any local .png or .jpg image to use as this game's Hero Banner",
                Icon = new IconInfo("\uEB9F"),
                Section = "Actions",
                Tags = [new Tag("Local")],
            });

            items.Add(new ListItem(new BrowseCustomIconCommand(effectiveGame, _game.Title, RefreshGallery, _onChanged))
            {
                Title = "Browse Local Game Icon / Cover...",
                Subtitle = "Pick any local .ico, .png, .jpg, or .exe file as this game's list icon",
                Icon = new IconInfo("\uE8B9"),
                Section = "Actions",
                Tags = [new Tag("Local")],
            });

            items.Add(new ListItem(new OpenArtCacheFolderCommand())
            {
                Title = "Open Local Art Cache Folder",
                Subtitle = ArtworkService.ArtCacheRoot,
                Icon = new IconInfo("\uE838"),
                Section = "Actions",
                Tags = [new Tag("Cache")],
            });
        }

        return [.. items];
    }

    private void RefreshGallery()
    {
        RaiseItemsChanged();
    }

    private GameEntry BuildEffectiveGame()
    {
        var ov = GameOverridesStore.Get(_game.HistoryKey);
        var updated = _game with
        {
            IconPath = !string.IsNullOrWhiteSpace(ov?.CustomIconPath) && File.Exists(ov.CustomIconPath)
                ? ov.CustomIconPath
                : _game.IconPath,
            HeroPath = !string.IsNullOrWhiteSpace(ov?.CustomHeroPath) && File.Exists(ov.CustomHeroPath)
                ? ov.CustomHeroPath
                : _game.HeroPath,
            ScreenshotFolderPath = ov?.ScreenshotFolderPath ?? _game.ScreenshotFolderPath,
            SteamAppIdOverride = ov?.SteamAppIdOverride ?? _game.SteamAppIdOverride,
        };

        return ArtworkService.ApplyCachedIgdbArtwork(updated, _settings.EnableIgdbArtwork);
    }

    private static bool MatchesQuery(ArtworkAsset asset, string query)
    {
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            bool matched = asset.Label.Contains(term, StringComparison.OrdinalIgnoreCase)
                || asset.Kind.Contains(term, StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(asset.FilePath).Contains(term, StringComparison.OrdinalIgnoreCase);

            if (!matched)
            {
                return false;
            }
        }
        return true;
    }
}

internal sealed partial class SetHeroArtworkCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly string _imagePath;
    private readonly Action _refreshGallery;
    private readonly Action _onChanged;

    public override string Name => "Set as Hero Banner";
    public override IconInfo Icon => new("\uEB9F");

    public SetHeroArtworkCommand(GameEntry game, string imagePath, Action refreshGallery, Action onChanged)
    {
        _game = game;
        _imagePath = imagePath;
        _refreshGallery = refreshGallery;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        GameOverridesStore.SetCustomHero(_game, _imagePath);
        _refreshGallery();
        _onChanged();
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Set hero banner for \"{0}\" to {1}.",
            _game.Title,
            Path.GetFileName(_imagePath))).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class SetIconArtworkCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly string _imagePath;
    private readonly Action _refreshGallery;
    private readonly Action _onChanged;

    public override string Name => "Set as Game Icon";
    public override IconInfo Icon => new("\uE8B9");

    public SetIconArtworkCommand(GameEntry game, string imagePath, Action refreshGallery, Action onChanged)
    {
        _game = game;
        _imagePath = imagePath;
        _refreshGallery = refreshGallery;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        GameOverridesStore.SetCustomIcon(_game, _imagePath);
        _refreshGallery();
        _onChanged();
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Set game icon for \"{0}\" to {1}.",
            _game.Title,
            Path.GetFileName(_imagePath))).Show();
        return CommandResult.KeepOpen();
    }
}

internal sealed partial class BrowseCustomHeroCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly string _originalTitle;
    private readonly Action _refreshView;
    private readonly Action _onChanged;

    public override string Name => "Browse Hero Banner Image...";
    public override IconInfo Icon => new("\uEB9F");

    public BrowseCustomHeroCommand(GameEntry game, string originalTitle, Action refreshView, Action onChanged)
    {
        _game = game;
        _originalTitle = originalTitle;
        _refreshView = refreshView;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        var chosen = FolderPicker.PickIconOrImageFile("Select a custom hero / banner image (.png, .jpg)");
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            GameOverridesStore.SetCustomHero(_game, chosen, _originalTitle);
            _refreshView();
            _onChanged();
            new ToastStatusMessage(string.Format(
                CultureInfo.InvariantCulture,
                "Updated hero banner: {0}",
                Path.GetFileName(chosen))).Show();
        }

        return CommandResult.KeepOpen();
    }
}

internal sealed partial class FetchSingleIgdbArtworkCommand : InvokableCommand
{
    private readonly GameEntry _game;
    private readonly SettingsManager _settings;
    private readonly Action _refreshGallery;
    private readonly Action _onChanged;

    public override string Name => "Fetch Artwork from IGDB";
    public override IconInfo Icon => new("\uE896");

    public FetchSingleIgdbArtworkCommand(
        GameEntry game,
        SettingsManager settings,
        Action refreshGallery,
        Action onChanged)
    {
        _game = game;
        _settings = settings;
        _refreshGallery = refreshGallery;
        _onChanged = onChanged;
    }

    public override CommandResult Invoke()
    {
        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Fetching IGDB artwork for \"{0}\"...",
            _game.Title)).Show();

        var game = _game;
        var settings = _settings;
        var refreshGallery = _refreshGallery;
        var onChanged = _onChanged;

        _ = Task.Run(async () =>
        {
            var (ok, message) = await ArtworkService.FetchIgdbArtworkForGameAsync(game, settings).ConfigureAwait(false);
            new ToastStatusMessage(message).Show();
            if (ok)
            {
                onChanged();
                refreshGallery();
            }
        });

        return CommandResult.KeepOpen();
    }
}

internal sealed partial class FetchMissingIgdbArtworkCommand : InvokableCommand
{
    private readonly SettingsManager _settings;
    private readonly Action _onUpdated;

    public override string Name => "Fetch Missing Artwork (IGDB)";
    public override IconInfo Icon => new("\uE896");

    public FetchMissingIgdbArtworkCommand(SettingsManager settings, Action onUpdated)
    {
        _settings = settings;
        _onUpdated = onUpdated;
    }

    public override CommandResult Invoke()
    {
        if (!_settings.EnableIgdbArtwork)
        {
            new ToastStatusMessage("IGDB artwork enrichment is turned OFF. Enable it in Configure Emulators, Achievements & IGDB Artwork.").Show();
            return CommandResult.KeepOpen();
        }

        var games = GameScanner.LoadCached(_settings);
        if (games.Count == 0)
        {
            new ToastStatusMessage("No cached games found. Run Scan Library (Ctrl+R) first.").Show();
            return CommandResult.KeepOpen();
        }

        new ToastStatusMessage(string.Format(
            CultureInfo.InvariantCulture,
            "Checking {0} cached game(s) for missing IGDB artwork...",
            games.Count)).Show();

        var settings = _settings;
        var onUpdated = _onUpdated;

        _ = Task.Run(async () =>
        {
            var (updated, _, message) = await ArtworkService
                .FetchMissingIgdbArtworkBatchAsync(games, settings)
                .ConfigureAwait(false);
            new ToastStatusMessage(message).Show();
            if (updated > 0)
            {
                onUpdated();
            }
        });

        return CommandResult.KeepOpen();
    }
}

internal sealed partial class OpenArtworkFileCommand : InvokableCommand
{
    private readonly string _filePath;

    public override string Name => "Open Image File";
    public override IconInfo Icon => new("\uE8A7");

    public OpenArtworkFileCommand(string filePath)
    {
        _filePath = filePath;
    }

    public override CommandResult Invoke()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _filePath,
                    UseShellExecute = true,
                });
            }
        }
        catch
        {
            // Ignore shell open errors.
        }
        return CommandResult.Dismiss();
    }
}

internal sealed partial class OpenArtCacheFolderCommand : InvokableCommand
{
    public override string Name => "Open Local Art Cache Folder";
    public override IconInfo Icon => new("\uE838");

    public override CommandResult Invoke()
    {
        ArtworkService.OpenArtCacheFolder();
        return CommandResult.Dismiss();
    }
}
