# YouTube links for Voice

Paste a YouTube link in Studio and use its audio for a voice. The link box appears in **Voice → Your voices**, in **Create reference voice** and **Build from recordings**. Without this add-on, Studio only accepts files there.

Install it from **Marketplace** in Studio. It needs a Studio version newer than 1.9.0-beta.63 (runtime contract 21).

The first use asks to download yt-dlp and Deno (68 MB). The package does not include them.

## Permission

[YouTube's terms](https://www.youtube.com/static?template=terms) don't allow downloading unless YouTube's service allows it, or YouTube and the rights holder give permission. They also restrict automated access. Use your own videos or ones you have permission to use. The same applies to the voice in the video.

## Limits

- One video per link, up to 60 minutes. In **Build from recordings**, the 60 minutes cover all the recordings together.
- Private, age-restricted, members-only, copy-protected, removed and region-blocked videos don't work. Neither do live streams until YouTube has the finished recording. The add-on never signs in or uses your browser's cookies.
- YouTube sometimes refuses downloads from a connection. Try later or add a file.

## How it works

[`src/YouTubeAudio.cs`](src/YouTubeAudio.cs) implements Studio's [audio add-on contract](https://github.com/tuckthomas/accessrelay-studio/blob/main/docs/extensions/installed-game-plugins.md#add-ons-that-supply-audio). It takes the video ID from the link and gives only that ID to yt-dlp. It asks for the AAC audio track in MP4, which Windows can read without FFmpeg. If there is none, it uses a small MP4 video that includes sound.

Studio keeps the audio in a temporary folder. It deletes it when you remove it, clear the editor, build the voice or close Studio.

The tools are in `%LOCALAPPDATA%\AccessRelayStudio\Plugins\youtube-audio`. Delete that folder to remove them.

| Tool | Source | License | Version |
| --- | --- | --- | --- |
| yt-dlp | [Official releases](https://github.com/yt-dlp/yt-dlp/releases) | Unlicense. The Windows program includes GPLv3+ parts. | Newest. Checked against the release's own SHA-256 list. |
| Deno | [Official releases](https://github.com/denoland/deno/releases) | MIT | 2.9.10, pinned by SHA-256 in the code. |

YouTube changes often stop older yt-dlp versions from working. The add-on looks for a new version once a week when a link is used, and after a failure it doesn't recognize. The checksum list comes from the same place as yt-dlp, so it catches a damaged download but not a compromised yt-dlp release.

## Build and check

Run these from the Marketplace root, with the Studio source in `../AccessRelayStudio-Source`.

```powershell
dotnet run --project plugins/youtube-audio/tests/YouTubeAudioVerification.csproj -c Release
dotnet run --project plugins/youtube-audio/tests/YouTubeAudioVerification.csproj -c Release -- --live <new folder>
python tools/package_youtube_audio.py
```

The first check never contacts YouTube. `--live` downloads the real tools and asks YouTube for a video that does not exist. The package goes to `artifacts/packages/youtube-audio/<version>`.

`python tools/package_youtube_audio.py --publish` writes it to `packages/` and adds it to `catalog.json`. Once that is pushed, every Studio user sees it.
