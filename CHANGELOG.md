# Changelog

## 0.1.4.0

- New **Excluded libraries** checkbox list on the plugin page, listing every Jellyfin library. Movies in a ticked library get no matinee program at all: no refreshment bumper, Coming Soon, serial chapter or pre-roll, and no bookmark moves.
- The list starts empty, so upgrading from 0.1.x changes nothing until a library is ticked. The choice is stored by library ID (`lstExcludedLibraryIds`).

## 0.1.3.1

- Added the plugin image (the cliffhanger hero poster) shown on Dashboard > Plugins. Future zips carry thumb.jpg and set "imagePath" in meta.json.

## 0.1.3.0

- Per-user bookmarks. Each user has their own place in the serials, and only that user's own playback (to the played-at percentage) moves it.
- Serials are now opt-in per user. The plugin page lists every Jellyfin user as a checkbox list (new users appear automatically). Unticked users still get the refreshment bumper, Coming Soon and the pre-roll, just no serial chapter, and their bookmark never moves.
- The old "Only these users" text box is gone. Selection is stored by user ID.
- Upgrading from 0.1.x: the old shared bookmark moves to one user once (the name in "Inherit the old shared bookmark", else the last user who played a chapter, else the only user), who is ticked automatically. The old SerialMatinee.state.json is left untouched so a rollback keeps it. New state is in SerialMatinee.users.json.
- The plugin page can manage the bookmark of any ticked user.

## 0.1.2.0

- First public release, built for Jellyfin 12.4 (`targetAbi` 12.4.0.0).
- The serials and pre-roll folders no longer ship with a preset path. Set them on the plugin page.

## 0.1.1.0 (private)

- Chapters may live in one-level chapter subfolders (for example `Chapter 1/part.mp4`) as well as directly in the serial folder.

## 0.1.0.0 (private)

- First build. One intro provider returns the whole matinee program: refreshment, coming soon, next serial chapter, pre-roll.
