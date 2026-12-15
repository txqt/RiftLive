# RiftLive

Windows desktop companion for League of Legends, built with WPF on .NET 8.
It reads your local League client and public data to show profiles, builds, meta,
draft advice, live match info and post-game results in one window.

![Rift Live main window](screenshot.png)

## Requirements

- Windows 10/11
- [.NET 8 SDK](https://dotnet.microsoft.com/download)
- League of Legends client (for live features)
- A Riot API key (optional; needed for Riot API features)

## Build and run

```
dotnet build RiftLive.csproj
dotnet run --project RiftLive.csproj
```

Checks (console test suite):

```
dotnet run --project Checks/Checks.csproj
```

## Riot API key

Keys are never stored in the repo. They live in
`%LOCALAPPDATA%\RiftLive\.env` as `RIOT_API_KEY=RGAPI-...`, written from the app's
settings window. Get a key at https://developer.riotgames.com.

## Data sources

Local League client (LCU), Riot API, Riot Data Dragon, and public stats sites
(OP.GG, Blitz.gg, Games of Legends) for meta and esports builds.

## License

MIT — see [LICENSE](LICENSE).

RiftLive isn't endorsed by Riot Games and doesn't reflect the views or opinions
of Riot Games or anyone officially involved in producing or managing Riot Games
properties. Riot Games and all associated properties are trademarks or registered
trademarks of Riot Games, Inc.
