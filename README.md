# SerialMatinee

A Jellyfin plugin that plays a Saturday-matinee program before your feature:

1. **Refreshment bumper** (optional): a "let's all go to the lobby" style clip
2. **Coming Soon** (optional)
3. **The next serial chapter**: one chapter per showing
4. **Pre-roll** (optional): your own studio or channel intro
5. The feature

The plugin remembers where each serial left off. The "next chapter" bookmark is stored in a file in the
plugin's configuration folder, so it survives server restarts. It only advances once a chapter has actually played
(by default to 90% or beyond), so skipping a chapter, stopping early, or resuming a movie does not use one up. When a
serial runs out, it moves on to the next serial folder.

Slots can be reordered or left out, and each user has their own bookmark in the serials (serials are switched on per user).

More from Somerled Design, including electronics kits, at [shop.somerled.design](https://shop.somerled.design).

> Status: early (0.1.x). Built against Jellyfin 12.4; it loads, scans serial folders, and queues the next chapter.
> Full matinee showings have had limited real-world testing so far. See *Client notes* below.

## Install

1. In Jellyfin, open **Dashboard → Plugins → Repositories → +**.
2. Add a repository named `Somerled.Design` with this URL:

   ```
   https://raw.githubusercontent.com/SomerledDesign/jellyfin-plugin-repo/main/manifest.json
   ```
3. Open **Catalog**, find **SerialMatinee** (category *Movies & Shows*), and install it.
4. Restart Jellyfin.

Requires Jellyfin **12.4** or newer.

## Set up your serials

Put each serial in its own folder, with one video file per chapter. Serials play in folder-name order and chapters
in natural file-name order (`Chapter 2` before `Chapter 10`):

```
serials/
  01 Flash Gordon (1936)/
    Chapter 01 - The Planet of Peril.mkv
    Chapter 02 - The Tunnel of Terror.mkv
    ...
  02 Buck Rogers (1939)/
    Chapter 01.mkv
    Chapter 02.mkv
refreshment/            (optional, one or more clips; one is picked at random)
coming-soon/            (optional)
pre-rolls/              (optional)
```

A chapter may also sit in its own one-level subfolder (`Chapter 1/part.mp4`). Loose video files directly in the
serials folder are skipped: they are assumed to be unsplit, multi-chapter files and are listed on the plugin page.
Each slot can point at a folder (a random video is picked) or at a single file.

Then:

1. Open **Dashboard → Plugins → SerialMatinee**, fill in the folder paths, and save.
2. The folders must be readable by the account Jellyfin runs as.
3. Click **Rescan folder**. The page shows what is up next, what was skipped, and recent chapters. It also has
   buttons for *Play previous*, *Skip to next*, *Reset to start*, and *Jump to serial/chapter*.

## Cinema Mode

Jellyfin only asks plugins for intros when **Cinema Mode** is on. In each user's profile or in the web client's
**Settings → Playback**, turn on **Enable cinema mode** (intros for movies) and make sure intros are allowed.
The matinee plays only when a movie is started from the beginning. Resuming partway through skips it.

## Client notes

- Intros ("pre-rolls") are queued by the server, but each client decides whether to play them. The Jellyfin web
  client does. Other apps (TV, phone, desktop) vary: some ignore them or play only the first. If your TV app skips
  the matinee, try a different Jellyfin client.
- The plugin does not transcode or re-encode anything. Chapters play like any other video file, so use files your
  clients can direct play, or let Jellyfin transcode them as usual.

## Settings

| Setting | Meaning |
| --- | --- |
| Enable | Master switch. |
| Serials folder | Folder of serial folders. No default. |
| Refreshment, Coming Soon, Pre-roll | Optional slot folders or files. No default. |
| Slot order | Comma list of `refreshment,comingsoon,serial,preroll`. |
| Chapter counts as played at (%) | Default 90. |
| Who gets a serial chapter | A checkbox list of every Jellyfin user. Opt-in: unticked users get no serial chapter but still get the other slots. Each ticked user has their own bookmark. |
| Excluded libraries | A checkbox list of every Jellyfin library. Movies in a ticked library get no matinee program (no bumper, Coming Soon, serial chapter or pre-roll). Empty by default. |

There is also a scheduled task, **SerialMatinee: rescan serials**, that re-reads the folders every 12 hours.

## Build

Requires the .NET 10 SDK.

```sh
dotnet build -c Release Jellyfin.Plugin.SerialMatinee.sln
dotnet run --project tests/SmTest     # logic tests (chapter order, subfolders, cursor)
```

Release zips are built with [JPRM](https://github.com/oddstr13/jellyfin-plugin-repository-manager) from `build.yaml`
(what the GitHub Actions release workflow does):

```sh
pip install jprm
jprm --verbosity=debug plugin build .
```

To install by hand, unzip into `<jellyfin data>/plugins/SerialMatinee_<version>/` and restart Jellyfin.

## Plugin image

No icon yet. To add one, drop a PNG at the repository root, set `image: "your-file.png"` in `build.yaml`,
and give the manifest an `imageUrl` that points at the raw file.

## License

GPL-3.0. See [LICENSE](LICENSE). Copyright (C) 2026 Somerled.Design.
