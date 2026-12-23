# RiftLive

Windows desktop companion for League of Legends, built with WPF on .NET 8.
It reads your local League client and public data to show profiles, builds, meta,
draft advice, live match info and post-game results in one window.

![Rift Live main window](screenshot.png)

## Download for Windows x64

Download **RiftLive-win-x64.zip** from the [latest release](https://github.com/txqt/RiftLive/releases/latest), extract the whole folder, and open `RiftLive.exe` on Windows 10/11. Keep the DLLs and `OcrModel` beside the executable. The ZIP includes .NET 8; no SDK, Python or ARAMGG key is required.

Run the League of Legends client for live features. A personal Riot API key is optional for Riot API features only.

## ARAM Mayhem overlay

When augment cards appear, RiftLive reads their titles locally and shows a grade,
score, win rate and pick rate above each recognized card for your champion.

<img src="docs/mayhem-badges.png" width="699" alt="Three Gold augment badges comparing Salvation, Big Brain and One Hit Wonder">

The **Augments** tab automatically filters the list to **Silver**, **Gold** or
**Prismatic** to match the offer. When the cards disappear, your previous filter
returns. Switch to **Items** to browse builds for your champion.

<img src="docs/mayhem-augments.png" width="290" alt="Ahri's augment list filtered to Gold"> <img src="docs/mayhem-items.png" width="290" alt="Ahri's starting items and boots">

*Overlay previews use sample data for Ahri.*

- **Ctrl+Shift+F** — interact with the overlay to select a badge, change the filter or browse items. Press again to return to the game.
- **Ctrl+Shift+O** — hide or show the overlay.

In **Settings → ARAM Mayhem overlay**, you can toggle badges, the side panel
and automatic rarity filtering independently. Automatic filtering is on by default.

## Build from source

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download) on Windows.

```
dotnet build src/RiftLive.csproj
dotnet run --project src/RiftLive.csproj
```

Checks (console test suite):

```
dotnet run --project Checks/Checks.csproj
```

## Augment OCR

RiftLive reads Mayhem card titles locally with PaddleOCR (PP-OCRv5 mobile detection
and Latin recognition)
via ONNX Runtime. Keep `OcrModel` next to the executable. No Python installation,
model download at startup, or remote screenshot processing is needed. Windows OCR
is the fallback for missing titles or an unavailable model. Build the self-contained Windows
x64 version with `dotnet publish src/RiftLive.csproj -c Release -r win-x64 --self-contained true`.
Model source and license are in `src/OcrModel/NOTICE.txt` and `src/OcrModel/LICENSE`.

## Riot API key

Keys are never stored in the repo. They live in
`%LOCALAPPDATA%\RiftLive\.env` as `RIOT_API_KEY=RGAPI-...`, written from the app's
settings window. Get a key at https://developer.riotgames.com.

## Optional ARAMGG overlay data

The normal client needs no ARAMGG key. It checks the configured static site's
manifest at startup and hourly, fetching a changed champion file only in Mayhem
draft or play. The URL contains the champion ID, not a player ID. A missing or
invalid release preserves the local cache in `%LOCALAPPDATA%\RiftLive\aramgg`.
A private Cloudflare Worker syncs [ARAMGG](https://aramgg.com/) statistics daily
from 07:15 Vietnam time. It triggers a GitHub job to publish complete updates
as [static files](https://riftlive-data.hovanthanh12102002.workers.dev/manifest.json).
The app ignores synthetic demo data and can use ARAMMeta and ARAMKit when
ARAMGG data is unavailable. Scores are rank percentiles, not win chances.

For a personal full sync only, set the environment variable `ARAMGG_API_KEY` to
your [developer key](https://data.dtodo.cn/developer.html?locale=en) and launch
with `--sync-aramgg`. This bypasses the static feed and can use one credit for
each uncached champion per version. Never commit or distribute a key.
See [static data publishing](backend/README.md) for operator setup.

## Data sources

Local League client (LCU), Riot API, Riot Data Dragon, and public stats sites
(OP.GG, Blitz.gg, Games of Legends) for meta and esports builds.

## License

MIT — see [LICENSE](LICENSE).

RiftLive isn't endorsed by Riot Games and doesn't reflect the views or opinions
of Riot Games or anyone officially involved in producing or managing Riot Games
properties. Riot Games and all associated properties are trademarks or registered
trademarks of Riot Games, Inc.
