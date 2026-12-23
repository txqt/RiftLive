using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using RiftLive;

static class PlayChecks
{
    static void Check(bool condition)
    {
        if (!condition) throw new Exception("Play check failed");
    }

    public static void Run(MainWindow window, Action<string, int, int> render)
    {
        var mock = new Fake();
        using var http = new HttpClient(mock) { BaseAddress = new Uri("https://127.0.0.1:9999/") };
        var api = new LeagueClient(http);
        ((RadioButton)window.FindName("PlayTab")).IsChecked = true;
        var pane = (PlayPane)window.FindName("Play");
        var groups = (ListBox)pane.FindName("Groups");
        var modes = (ListBox)pane.FindName("Modes");
        Button Button(string name) => (Button)pane.FindName(name);
        void Click(string name)
        {
            Check(Button(name).IsEnabled);
            Button(name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }
        void Poll(string phase) => pane.Poll(api, mock.Phase = phase, default).GetAwaiter().GetResult();
        var heading = (TextBlock)pane.FindName("GroupName");
        modes.SelectedIndex = 1;
        Lang.Apply("vi");
        Check(heading.Text == Lang.T("LobbyGroup.Rift") && ((PlayQueue)modes.SelectedItem).Label == Lang.T("Mode.SoloDuo"));
        Lang.Apply("en");
        Check(heading.Text == Lang.T("LobbyGroup.Rift") && ((PlayQueue)modes.SelectedItem).Id == 420);
        render("play-offline", 1104, 729);
        Check(!Button("Create").IsEnabled && !Button("Find").IsEnabled);
        Poll("None");
        Check(groups.Items.Count == 3 && modes.Items.Count == 1);
        groups.SelectedIndex = 1;
        Check(modes.Items.Count == 2);
        modes.SelectedIndex = 1;
        Check(((PlayQueue)modes.SelectedItem).Id == 2400 && mock.Writes.Count == 0);
        render("play-modes", 1104, 729);
        groups.SelectedIndex = 0;
        Click("Create");
        Check(mock.Writes.Single() == "POST /lol-lobby/v2/lobby" && mock.Body.GetProperty("queueId").GetInt32() == 420);
        Poll("Lobby");
        Check(!Button("Create").IsEnabled && !Button("Find").IsEnabled);
        var first = (ComboBox)pane.FindName("First");
        var second = (ComboBox)pane.FindName("Second");
        first.SelectedValue = second.SelectedValue = "MIDDLE";
        Check(!Button("Apply").IsEnabled);
        second.SelectedValue = "JUNGLE";
        Poll("Lobby");
        render("play-positions", 944, 521);
        Click("Apply");
        Check(mock.Writes.Last() == "PUT /lol-lobby/v2/lobby/members/localMember/position-preferences" &&
              mock.Body.GetProperty("firstPreference").GetString() == "MIDDLE" && mock.Body.GetProperty("secondPreference").GetString() == "JUNGLE");
        mock.Party = mock.Party with { CanStartActivity = true, LocalMember = new(5, true, "MIDDLE", "JUNGLE") };
        Poll("Lobby");
        Check(Button("Find").IsEnabled && !Button("Apply").IsEnabled);
        mock.Party = mock.Party with { PartyId = "other" };
        Click("Find");
        Check(mock.Writes.Count == 2);
        Poll("Lobby");
        Click("Find");
        Check(mock.Writes.Last() == "POST /lol-lobby/v2/lobby/matchmaking/search");
        Poll("Matchmaking");
        Check(!Button("Leave").IsEnabled && !Button("Find").IsEnabled);
        mock.Phase = "ReadyCheck";
        Click("Cancel");
        Check(mock.Writes.Count == 3);
        Poll("Matchmaking");
        Click("Cancel");
        Check(mock.Writes.Last() == "DELETE /lol-lobby/v2/lobby/matchmaking/search");
        Poll("Lobby");
        Click("Leave");
        Check(mock.Writes.Last() == "DELETE /lol-lobby/v2/lobby" && mock.Writes.Count == 5);
        Poll("None");
        mock.Phase = "Lobby";
        Click("Create");
        Check(mock.Writes.Count == 5);
        pane.Poll(null, "", default).GetAwaiter().GetResult();
        Check(!Button("Create").IsEnabled && !Button("Leave").IsEnabled);
        var withMembers = JsonSerializer.Deserialize<Lobby>("""
            {"partyId":"p","gameConfig":{"queueId":2400},"localMember":{"summonerId":1,"isLeader":true},"canStartActivity":true,
             "members":[{"summonerId":1,"summonerName":"Me","isLeader":true},{"summonerId":2,"summonerName":"Other","isLeader":false}]}
            """, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Check(withMembers.IsLeader && withMembers.Members.Length == 2 && withMembers.Members[1].Name == "Other" && !withMembers.Members[1].IsLeader);
        mock.Phase = "Lobby";
        Check(Lobby.SplitRiotId("River Light#MID", out var idName, out var idTag) && idName == "River Light" && idTag == "MID");
        Check(!Lobby.SplitRiotId("NoTag", out _, out _) && !Lobby.SplitRiotId("#MID", out _, out _) && !Lobby.SplitRiotId("Name#", out _, out _));
        Check(api.RiotId(9, default).GetAwaiter().GetResult() == "Other#TAG");
        var unnamed = mock.Party with { Members = [new(9, "", true), new(8, "Known", false)] };
        Check(unnamed.WithNames(new Dictionary<long, string> { [9] = "Other#TAG" }).Members[0].Name == "Other#TAG" &&
              unnamed.WithNames(new Dictionary<long, string> { [9] = "Other#TAG" }).Members[1].Name == "Known" &&
              unnamed.WithNames(new Dictionary<long, string>()).Members[0].Name == "#9");
        api.Invite(mock.Party, "Other#TAG", default).GetAwaiter().GetResult();
        Check(mock.Writes.TakeLast(2).First() == "POST /lol-summoner/v2/summoners/names" &&
            mock.Writes.Last() == "POST /lol-lobby/v2/lobby/invitations" &&
            mock.Body[0].GetProperty("toSummonerId").GetInt64() == 9);
        api.Kick(mock.Party, 9, default).GetAwaiter().GetResult();
        Check(mock.Writes.Last() == "POST /lol-lobby/v2/lobby/members/9/kick");
        api.Promote(mock.Party, 9, default).GetAwaiter().GetResult();
        Check(mock.Writes.Last() == "POST /lol-lobby/v2/lobby/members/9/promote");
        Poll("EndOfGame");
        Check(Button("SkipEnd").Visibility == Visibility.Visible && Button("SkipEnd").IsEnabled);
        Click("SkipEnd");
        Check(mock.Writes.Last() == "POST /lol-end-of-game/v1/state/dismiss-stats");
        Poll("PreEndOfGame");
        Click("SkipEnd");
        Check(mock.Writes.Last() == "POST /lol-pre-end-of-game/v1/skip-pre-end-of-game");
        Poll("Lobby");
        Check(Button("SkipEnd").Visibility == Visibility.Collapsed);
        try { api.SkipEndGame("PreEndOfGame", default).GetAwaiter().GetResult(); throw new Exception("Expected stale phase error."); }
        catch (InvalidOperationException) { }
        // The session alone: poll, stale answer, guarded action. No window involved.
        var session = new LobbySession();
        session.Poll(api, "Lobby", default).GetAwaiter().GetResult();
        Check(session.Client == api && session.Current.Lobby != null && session.Current.Ready);
        mock.Party = mock.Party with { PartyId = "later" };
        var gate = new TaskCompletionSource();
        mock.Gate = gate;
        var stale = session.Poll(api, "Lobby", default);
        session.Reset();
        gate.SetResult();
        stale.GetAwaiter().GetResult();
        Check(session.Current.Lobby == null && session.Client == null);
        mock.Gate = null;
        session.Poll(api, "Lobby", default).GetAwaiter().GetResult();
        var error = session.Run((client, shown) => client.LeaveLobby(shown, default)).GetAwaiter().GetResult();
        Check(error == null && session.Current.Lobby == null && !session.Current.Ready);
        Console.WriteLine("LobbySession: stale poll dropped after reset, action invalidates the lobby.");
        Console.WriteLine("Play modes, lobby, positions, matchmaking, end-of-game skip and stale-state checks passed.");
    }

    class Fake : HttpMessageHandler
    {
        public string Phase = "None";
        public Lobby Party = new("party", new(420, true, false, false), new(5, true, "", ""), false);
        public List<string> Writes = [];
        public JsonElement Body;
        public TaskCompletionSource? Gate;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Gate != null) await Gate.Task;
            var path = request.RequestUri.AbsolutePath;
            if (request.Method != HttpMethod.Get)
            {
                Writes.Add($"{request.Method} {path}");
                if (request.Content != null) Body = await request.Content.ReadFromJsonAsync<JsonElement>(token);
                if (path == "/lol-summoner/v2/summoners/names")
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new[] { new { summonerId = 9, displayName = "Other#TAG" } }) };
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            object data = path switch
            {
                "/lol-gameflow/v1/gameflow-phase" => Phase,
                _ when path.StartsWith("/lol-summoner/v1/summoners/") => new { summonerId = 9, gameName = "Other", tagLine = "TAG" },
                "/lol-lobby/v2/lobby" => Party,
                "/lol-game-queues/v1/queues" => new PlayQueue[]
                {
                    new(400, "Unavailable", "kSummonersRift", false, true, "Available"),
                    new(420, "Ranked Solo/Duo", "kSummonersRift", true, true, "Available"),
                    new(440, "Hidden", "kSummonersRift", true, false, "Available"),
                    new(450, "ARAM", "kARAM", true, true, "Available"),
                    new(480, "Closed", "kSummonersRift", true, true, "Closed"),
                    new(2400, "ARAM Mayhem", "kARAM", true, true, "Available"),
                    new(4310, "Classic", "kJade", true, true, "Available")
                },
                _ => throw new Exception("Unexpected lobby read")
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(data) };
        }
    }
}
