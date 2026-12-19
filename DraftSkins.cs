using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RiftLive;

public partial class DraftPane
{
    sealed record SkinOption(int Id, string Title, ImageSource? Tile);

    // Tiles are small and never change, so they are kept across games; all access is on the UI thread.
    static readonly Dictionary<int, ImageSource?> Tiles = [];
    readonly Dictionary<int, int> skinPicks = SkinPicks.Load();
    (long Game, int Champion)? skinKey;
    int skinRequest;
    bool fillingSkins;

    // One fetch per champion per game; a failed list stays hidden instead of retrying on every poll.
    void LoadSkins(DraftSession s)
    {
        var id = s.Me?.ChampionId ?? 0;
        if (!s.Locked || id <= 0 || client == null) { SkinPanel.Visibility = Visibility.Collapsed; return; }
        if (skinKey == (s.GameId, id)) return;
        skinKey = (s.GameId, id);
        var request = ++skinRequest;
        Skin.ItemsSource = null;
        SkinPanel.Visibility = Visibility.Collapsed;
        // Queued so the fetch never runs inside the session poll that still holds the client gate.
        _ = Dispatcher.InvokeAsync(() => FetchSkins(s, request));
    }

    async Task FetchSkins(DraftSession s, int request)
    {
        var api = client;
        if (api == null) return;
        try
        {
            var all = await api.Skins(stop);
            if (request != skinRequest || session?.GameId != s.GameId || s.Me is not { } me) return;
            var owned = SkinPicks.Owned(all);
            if (owned.Length == 0) return;
            var options = await Task.WhenAll(owned.Select(async x => new SkinOption(x.Id, x.Title, await Tile(api, x))));
            if (request != skinRequest || session?.GameId != s.GameId || s.Me is not { } latest) return;
            fillingSkins = true;
            try
            {
                Skin.ItemsSource = options;
                Skin.SelectedItem = options.FirstOrDefault(x => x.Id == skinPicks.GetValueOrDefault(latest.ChampionId))
                    ?? options.FirstOrDefault(x => x.Id == latest.SelectedSkinId) ?? options[0];
            }
            finally { fillingSkins = false; }
            SkinPanel.Visibility = Visibility.Visible;
            if (skinPicks.TryGetValue(latest.ChampionId, out var saved) && saved != latest.SelectedSkinId &&
                options.FirstOrDefault(x => x.Id == saved) is { } wanted) await ApplySkin(s, wanted);
        }
        catch (Exception ex) when (AdviceView.Unavailable(ex)) { }
    }

    async Task<ImageSource?> Tile(LeagueClient api, CarouselSkin skin)
    {
        if (Tiles.TryGetValue(skin.Id, out var cached)) return cached;
        try
        {
            var bytes = await api.Asset(skin.TileAsset, stop);
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return Tiles[skin.Id] = image;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or NotSupportedException) { return Tiles[skin.Id] = null; }
    }

    async void SkinChanged(object sender, SelectionChangedEventArgs e)
    {
        if (fillingSkins || Skin.SelectedItem is not SkinOption skin || session is not { } s || s.Me is not { } me || me.ChampionId <= 0) return;
        skinPicks[me.ChampionId] = skin.Id;
        SkinPicks.Save(skinPicks);
        if (skin.Id != me.SelectedSkinId) await ApplySkin(s, skin);
    }

    async Task ApplySkin(DraftSession s, SkinOption skin)
    {
        await Run(async api =>
        {
            await api.SelectSkin(s, skin.Id, stop);
            Feedback.Text = Lang.T("Draft.SkinApplied", skin.Title);
        });
    }
}
